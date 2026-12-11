using System.Diagnostics;
using System.Text.Json;
using System.Windows.Forms;

namespace LifelineHelper;

internal static class UpdateWorker
{
    private static readonly string TempRoot =
        Path.Combine(Path.GetTempPath(), "LifelineUpdate");

    private static string ClientsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VibeSkua", "lifeline", "clients");

    internal static int ExitCode = 2;

    public static void Run(string requestPath)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new UpdateWindow(requestPath));
    }

    internal static int Apply(string requestPath, Action<UpdateEvent> report)
    {
        UpdatePhase phase = UpdatePhase.None;

        void ReportDetail(string message)
        {
            Program.Log(message);
            report(UpdateEvent.Detail(phase, message));
        }

        // Program helpers already write to helper.log; forward their lines to the
        // window without logging them a second time.
        void HelperDetail(string message) => report(UpdateEvent.Detail(phase, message));

        void Start(UpdatePhase next, string message, int progress)
        {
            phase = next;
            Program.Log(message);
            report(UpdateEvent.Started(next, message, progress));
        }

        void Done(UpdatePhase completed, string message, int progress)
        {
            Program.Log(message);
            report(UpdateEvent.Completed(completed, message, progress));
        }

        void Fail(UpdatePhase failed, string message)
        {
            if (failed != UpdatePhase.None) phase = failed;
            Program.Log(message);
            report(UpdateEvent.Failed(failed, message));
        }

        int Finish(int code, string message)
        {
            ExitCode = code;
            report(UpdateEvent.Finished(code == 0, code, message));
            return code;
        }

        Mutex mutex;
        bool mine;
        try { mutex = new Mutex(true, @"Global\LifelineUpdaterMutex", out mine); }
        catch (AbandonedMutexException) { mutex = new Mutex(false, @"Global\LifelineUpdaterMutex", out _); mine = true; }

        using (mutex)
        {
            if (!mine)
            {
                Fail(UpdatePhase.None, "Another update is already running.");
                return Finish(1, "Update already in progress.");
            }

            try
            {
                RestartRequest? req;
                try { req = JsonSerializer.Deserialize<RestartRequest>(File.ReadAllText(requestPath)); }
                catch (Exception ex)
                {
                    Fail(UpdatePhase.None, $"Could not read the update request: {ex.Message}");
                    return Finish(2, "Update failed.");
                }

                if (req?.StagingDir is null || !Directory.Exists(req.StagingDir))
                {
                    Fail(UpdatePhase.None, "Staging folder missing — nothing was changed.");
                    return Finish(2, "Update failed.");
                }

                ReportDetail($"Applying update from {req.StagingDir}");

                RelaunchPlan plan = Program.BuildPlanFromRegistry(req, req.StagingDir);
                ReportDetail($"Plan: host='{Path.GetFileName(plan.HostExe)}', {plan.Clients.Count} client(s).");
                foreach (var c in plan.Clients)
                    ReportDetail($"  client {c.Pid} ({Program.GetAccountName(c.Args)}): {Path.GetFileName(c.Exe)}");

                SweepOldTempCopies();

                Start(UpdatePhase.CloseClients, "Closing VibeSkua and Skua clients...", 18);
                Program.KillAllVibeSkua(HelperDetail);
                Done(UpdatePhase.CloseClients, "VibeSkua closed.", 36);

                Start(UpdatePhase.ReplaceFiles, "Replacing plugin and helper files...", 48);
                ReportDetail("Stopping resident helper...");
                Program.KillByName("LifelineHelper", HelperDetail);

                string pluginDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "VibeSkua", "plugins");
                string helperDir = Path.Combine(pluginDir, "Lifeline");
                bool ok = Program.CopyFiles(req.StagingDir, pluginDir, helperDir, HelperDetail);

                if (!ok)
                {
                    Fail(UpdatePhase.ReplaceFiles, "File replacement failed. Previous files were restored.");
                    return Finish(4, "Update failed.");
                }

                try { Directory.Delete(req.StagingDir, true); } catch { }
                try { File.Delete(requestPath); } catch { }
                Done(UpdatePhase.ReplaceFiles, "Plugin and helper files replaced.", 70);

                Start(UpdatePhase.Relaunch, "Relaunching VibeSkua...", 82);

                string planPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "VibeSkua", "lifeline", "relaunch-plan.json");
                try { plan.Save(planPath); }
                catch (Exception ex)
                {
                    Fail(UpdatePhase.Relaunch, $"Could not write the relaunch plan: {ex.Message}");
                    return Finish(2, "Update failed.");
                }

                int newHostPid = Program.RunRelaunchPlan(planPath, helperDir, HelperDetail);

                if (newHostPid > 0 && !Program.IsHelperProcessRunning())
                {
                    ReportDetail("Starting new helper...");
                    try
                    {
                        string newHelperExe = Path.Combine(helperDir, "LifelineHelper.exe");
                        if (File.Exists(newHelperExe))
                        {
                            var psi = new ProcessStartInfo(newHelperExe)
                            {
                                UseShellExecute = false,
                                CreateNoWindow = true,
                                WorkingDirectory = helperDir,
                            };
                            psi.ArgumentList.Add("--host-pid");
                            psi.ArgumentList.Add(newHostPid.ToString());
                            Process.Start(psi)?.Dispose();
                            ReportDetail($"  spawned LifelineHelper.exe (--host-pid {newHostPid})");
                        }
                    }
                    catch (Exception ex) { ReportDetail($"  helper start failed: {ex.Message}"); }
                }

                try { Directory.Delete(ClientsDir, true); } catch { }

                if (newHostPid <= 0)
                {
                    Fail(UpdatePhase.Relaunch, "Files were updated, but VibeSkua could not be relaunched. Start VibeSkua manually.");
                    return Finish(3, "VibeSkua was not relaunched.");
                }

                Done(UpdatePhase.Relaunch, "VibeSkua relaunched.", 100);
                return Finish(0, "Update complete.");
            }
            catch (Exception ex)
            {
                Fail(phase, $"FATAL: {ex}");
                return Finish(2, "Update failed.");
            }
        }
    }

    private static void SweepOldTempCopies()
    {
        try
        {
            if (!Directory.Exists(TempRoot)) return;
            foreach (string dir in Directory.GetDirectories(TempRoot))
            {
                try
                {
                    if (DateTime.UtcNow - Directory.GetCreationTimeUtc(dir) > TimeSpan.FromHours(1))
                        Directory.Delete(dir, true);
                }
                catch { }
            }
        }
        catch { }
    }
}
