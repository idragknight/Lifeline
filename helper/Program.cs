using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace LifelineHelper;

internal static class Program
{
    private static readonly string[] RequestDirs =
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VibeSkua", "lifeline", "requests"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Skua",     "lifeline", "requests"),
    };

    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VibeSkua", "lifeline", "helper.log");

    private static readonly object LogLock = new();
    private static readonly ConcurrentDictionary<string, byte> ActiveFiles = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan PidDeathTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StaleProcessingAge = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan UpdateLockTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MutexHandoffTimeout = TimeSpan.FromSeconds(60);

    private static ManualResetEventSlim? _shutdownEvent;
    private static volatile bool IsUpdating = false;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0].Equals("--preview-update-fail", StringComparison.OrdinalIgnoreCase))
            return UpdateWindow.ShowPreview(failure: true);

        if (args.Length >= 1 && args[0].Equals("--preview-update", StringComparison.OrdinalIgnoreCase))
            return UpdateWindow.ShowPreview(failure: false);

        if (args.Length >= 2 && args[0].Equals("--apply-update", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                UpdateWorker.Run(args[1]);
                return UpdateWorker.ExitCode;
            }
            catch (Exception ex)
            {
                try { Console.Error.WriteLine($"Update failed: {ex}"); } catch { }
                return 2;
            }
        }

        string? resumePlanPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--resume-relaunch" && i + 1 < args.Length)
            {
                resumePlanPath = args[i + 1];
                break;
            }
        }
        bool resumeMode = resumePlanPath is not null;

        Mutex mutex;
        if (resumeMode)
        {
            mutex = new Mutex(initiallyOwned: false, name: @"Global\LifelineHelperMutex");
            try
            {
                if (!mutex.WaitOne(MutexHandoffTimeout))
                {
                    try { Console.Error.WriteLine("Handoff: timed out waiting for old helper to exit."); } catch { }
                    mutex.Dispose();
                    return 1;
                }
            }
            catch (AbandonedMutexException)
            {
                Log("Handoff: mutex was abandoned by old helper; acquired.");
            }
        }
        else
        {
            mutex = new Mutex(initiallyOwned: true, name: @"Global\LifelineHelperMutex", out bool createdNew);
            if (!createdNew)
            {
                try { Console.Error.WriteLine("LifelineHelper is already running."); } catch { }
                mutex.Dispose();
                return 1;
            }
        }

        try
        {
            Log($"LifelineHelper starting (pid {Environment.ProcessId}, mode={(resumeMode ? "resume" : "normal")})");
            WriteVersionFile();

            int resumedHostPid = 0;
            if (resumeMode)
            {
                try { resumedHostPid = RunRelaunchPlan(resumePlanPath!); }
                catch (Exception ex) { Log($"Resume relaunch failed: {ex}"); }
                if (resumedHostPid <= 0)
                    Log("Resume: no host was relaunched; helper will keep running idle.");
            }

            List<FileSystemWatcher> watchers = new();
            try
            {
                foreach (string dir in RequestDirs)
                {
                    Directory.CreateDirectory(dir);
                    ProcessPending(dir);

                    FileSystemWatcher watcher = new(dir, "*.restart.json")
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                        IncludeSubdirectories = false,
                        EnableRaisingEvents = true,
                    };
                    watcher.Created += (_, e) => _ = Task.Run(() => ProcessRequest(e.FullPath));
                    watchers.Add(watcher);
                }

                Log("Watching for restart requests. Ctrl+C to stop.");

                using ManualResetEventSlim shutdown = new(false);
                _shutdownEvent = shutdown;

                _ = Task.Run(async () =>
                {
                    while (!shutdown.IsSet)
                    {
                        try { await Task.Delay(TimeSpan.FromSeconds(30)); } catch { }
                        if (shutdown.IsSet) return;
                        foreach (string dir in RequestDirs)
                        {
                            try { ProcessPending(dir); } catch { }
                        }
                    }
                });

                Thread trayThread = new(() => RunTrayIcon(shutdown)) { IsBackground = true };
                trayThread.SetApartmentState(ApartmentState.STA);
                trayThread.Start();

                try { Console.CancelKeyPress += (_, e) => { e.Cancel = true; shutdown.Set(); }; } catch { }
                try { AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { shutdown.Set(); } catch { } }; } catch { }

                int hostPid = resumedHostPid;
                if (hostPid <= 0)
                {
                    for (int i = 0; i < args.Length; i++)
                    {
                        if (args[i] == "--host-pid" && i + 1 < args.Length)
                        {
                            int.TryParse(args[i + 1], out hostPid);
                            break;
                        }
                    }
                }

                if (hostPid > 0)
                {
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            using var host = Process.GetProcessById(hostPid);
                            Log($"Monitoring host process (pid {hostPid})...");
                            host.WaitForExit();

                            if (!IsUpdating)
                            {
                                Log($"Host process (pid {hostPid}) exited. Shutting down helper.");
                                shutdown.Set();
                            }
                            else
                            {
                                Log("Host exited during update; helper staying alive to finish handoff.");
                            }
                        }
                        catch (ArgumentException)
                        {
                            if (!IsUpdating)
                            {
                                Log($"Host process (pid {hostPid}) not found. Shutting down helper.");
                                shutdown.Set();
                            }
                        }
                        catch (Exception ex)
                        {
                            Log($"Error monitoring host process: {ex.Message}");
                        }
                        finally
                        {
                            if (!IsUpdating) shutdown.Set();
                        }
                    });
                }

                shutdown.Wait();
                return 0;
            }
            finally
            {
                foreach (FileSystemWatcher w in watchers)
                {
                    try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            Log($"Fatal: {ex}");
            return 2;
        }
        finally
        {
            try { mutex.ReleaseMutex(); } catch { }
            try { mutex.Dispose(); } catch { }
        }
    }

    // ========================================================================
    //  UPDATE FLOW (SPAWNS A DETACHED UPDATER VIA WSCRIPT)
    // ========================================================================
    private static void PerformUpdate(RestartRequest req, string requestPath)
    {
        IsUpdating = true;
        Log($"Update requested by {req.Username}. Preparing detached updater...");

        try
        {
            string helperSrc = AppDomain.CurrentDomain.BaseDirectory;
            string runDir = Path.Combine(Path.GetTempPath(), "LifelineUpdate", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runDir);

            // Copy ALL files to ensure no missing dependencies
            foreach (string f in Directory.GetFiles(helperSrc))
            {
                File.Copy(f, Path.Combine(runDir, Path.GetFileName(f)), true);
            }

            string workerExe = Path.Combine(runDir, "LifelineHelper.exe");
            string vbsPath = Path.Combine(Path.GetTempPath(), $"LifelineUpdate_{Guid.NewGuid():N}.vbs");

            // The request file is normally deleted by ProcessRequest's finally block
            // as soon as PerformUpdate returns. Hand the detached worker a private
            // copy so it always has a request to read.
            string workerRequest = Path.Combine(runDir, "update-request.json");
            File.Copy(requestPath, workerRequest, overwrite: true);

            // VibeSkua puts every client it launches in a job object with
            // KILL_ON_JOB_CLOSE. Children (this helper, wscript) inherit that
            // job, so a normally spawned updater would be killed the moment the
            // updater closes the host/client that owns the job. Let the WMI
            // service (a separate process, not in the job) create the updater
            // so it survives. If WMI reports an error, tell the user instead of
            // failing silently.
            string content = $@"
Set Wmi = GetObject(""winmgmts:{{impersonationLevel=impersonate}}!\\.\root\cimv2"")
Set Proc = Wmi.Get(""Win32_Process"")
rc = Proc.Create(""""""{workerExe}"""" --apply-update """"{workerRequest}"""""", ""{runDir}"", Null, pid)
If rc <> 0 Then
  MsgBox ""Lifeline could not start the updater (WMI error "" & rc & "")."", 48, ""Lifeline Update""
End If
CreateObject(""Scripting.FileSystemObject"").DeleteFile WScript.ScriptFullName
";
            // Use Unicode so WSH parses paths containing non-ASCII characters correctly.
            File.WriteAllText(vbsPath, content, Encoding.Unicode);

            ProcessStartInfo psi = new ProcessStartInfo("wscript.exe", $"\"{vbsPath}\"")
            {
                UseShellExecute = true
            };
            Process.Start(psi);

            Log("  Detached updater spawned via WScript. Helper exiting now.");
            _shutdownEvent?.Set();
        }
        catch (Exception ex)
        {
            Log($"  failed to prep updater: {ex.Message}");
            IsUpdating = false;
        }
    }

    // ========================================================================
    //  SHARED CORE
    // ========================================================================
    
    internal static bool IsManagedVibeSkuaProcess(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        string normalized = processName.Replace(" ", "").ToLowerInvariant();
        if (normalized.Contains("manager")) return false;
        return processName.StartsWith("VibeSkua", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("Skua", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsProcessAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    internal static string GetAccountName(IReadOnlyList<string> args)
    {
        for (int i = 0; i + 1 < args.Count; i++)
        {
            string a = args[i];
            if ((a.Equals("-u", StringComparison.OrdinalIgnoreCase) || a.Equals("--user", StringComparison.OrdinalIgnoreCase))
                && !string.IsNullOrWhiteSpace(args[i + 1]))
                return args[i + 1].Trim();
        }
        return "unknown";
    }

    private static string RedactArgs(IReadOnlyList<string> args)
    {
        var parts = new List<string>(args.Count);
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if ((a.Equals("-p", StringComparison.OrdinalIgnoreCase)
                 || a.Equals("--password", StringComparison.OrdinalIgnoreCase)
                 || a.Equals("--gh-token", StringComparison.OrdinalIgnoreCase))
                && i + 1 < args.Count)
            {
                parts.Add(a);
                parts.Add("***");
                i++;
                continue;
            }
            parts.Add(a.Contains(' ') ? $"\"{a}\"" : a);
        }
        return string.Join(" ", parts);
    }

    internal static RelaunchPlan BuildPlanFromRegistry(RestartRequest triggerReq, string stagingDir)
    {
        var clients = new List<ClientEntry>();
        var seenPids = new HashSet<int>();

        clients.Add(new ClientEntry
        {
            Pid = triggerReq.Pid,
            Exe = triggerReq.Exe,
            Args = triggerReq.Args.ToList()
        });
        seenPids.Add(triggerReq.Pid);

        string clientsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VibeSkua", "lifeline", "clients");
        if (Directory.Exists(clientsDir))
        {
            foreach (string f in Directory.GetFiles(clientsDir, "*.json"))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<RestartRequest>(File.ReadAllText(f));
                    if (r is null || r.Pid <= 0) continue;
                    if (seenPids.Contains(r.Pid)) continue;
                    if (!IsProcessAlive(r.Pid)) continue;
                    if (string.IsNullOrWhiteSpace(r.Exe) || !File.Exists(r.Exe)) continue;

                    clients.Add(new ClientEntry { Pid = r.Pid, Exe = r.Exe, Args = r.Args.ToList() });
                    seenPids.Add(r.Pid);
                }
                catch { }
            }
        }

        return new RelaunchPlan
        {
            HostPid = 0,
            HostExe = triggerReq.Exe,
            HostArgs = new List<string>(),
            Clients = clients,
            StagedVersion = GetAssemblyVersion(Path.Combine(stagingDir, "Lifeline.dll")),
            CreatedAt = DateTime.UtcNow.ToString("O")
        };
    }

    internal static void KillByName(string name, Action<string>? report = null)
    {
        void L(string m) { Log(m); report?.Invoke(m); }
        for (int round = 0; round < 3; round++)
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); } catch { return; }
            if (procs.Length == 0) return;
            foreach (var p in procs)
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    bool sent = false;
                    try { sent = p.CloseMainWindow(); } catch { }
                    if (!sent || !p.WaitForExit(5000))
                    {
                        L($"  {name} pid {p.Id} ignored close; killing.");
                        try { p.Kill(); } catch { }
                        p.WaitForExit(10000);
                    }
                }
                catch (Exception ex) { L($"  {name} close pid failed: {ex.Message}"); }
                finally { p.Dispose(); }
            }
        }
    }

    internal static void KillAllVibeSkua(Action<string>? report = null)
    {
        void L(string m) { Log(m); report?.Invoke(m); }
        for (int round = 0; round < 3; round++)
        {
            Process[] all;
            try { all = Process.GetProcesses(); } catch { return; }
            var targets = new List<Process>();
            foreach (var p in all)
            {
                try
                {
                    if (p.Id == Environment.ProcessId) { p.Dispose(); continue; }
                    if (!IsManagedVibeSkuaProcess(p.ProcessName)) { p.Dispose(); continue; }
                    targets.Add(p);
                }
                catch { p.Dispose(); }
            }
            if (targets.Count == 0)
            {
                L($"  round {round + 1}: no managed VibeSkua processes remain");
                return;
            }
            foreach (var p in targets)
            {
                try
                {
                    L($"  round {round + 1}: {p.ProcessName} pid {p.Id}");
                    bool sent = p.CloseMainWindow();
                    if (!sent || !p.WaitForExit(5000))
                    {
                        try { p.Kill(); } catch (Exception ex) { L($"    Kill failed: {ex.Message}"); }
                        p.WaitForExit(10000);
                    }
                }
                catch (Exception ex) { L($"    error: {ex.Message}"); }
                finally { p.Dispose(); }
            }
            Thread.Sleep(1000);
        }
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == Environment.ProcessId) { p.Dispose(); continue; }
                    if (IsManagedVibeSkuaProcess(p.ProcessName))
                        L($"WARNING: {p.ProcessName} pid {p.Id} still running after kill rounds");
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }
    }

    internal static bool IsHelperProcessRunning()
    {
        try
        {
            Process[] procs = Process.GetProcessesByName("LifelineHelper");
            bool any = procs.Length > 0;
            foreach (Process p in procs) { try { p.Dispose(); } catch { } }
            return any;
        }
        catch { return false; }
    }

    internal static bool CopyFiles(string staging, string pluginDir, string helperDir, Action<string>? report = null)
    {
        void L(string m) { Log(m); report?.Invoke(m); }
        string? Find(string fileName)
        {
            string root = Path.Combine(staging, fileName);
            if (File.Exists(root)) return root;
            try
            {
                foreach (string f in Directory.EnumerateFiles(staging, fileName, SearchOption.AllDirectories))
                    return f;
            }
            catch { }
            return null;
        }
        var copies = new List<(string Src, string Dst)>();
        string? pluginSrc = Find("Lifeline.dll");
        if (pluginSrc is not null) copies.Add((pluginSrc, Path.Combine(pluginDir, "Lifeline.dll")));
        else L("WARNING: Lifeline.dll not found in staging.");
        foreach (string f in new[] { "LifelineHelper.exe", "LifelineHelper.dll", "LifelineHelper.deps.json", "LifelineHelper.runtimeconfig.json" })
        {
            string? src = Find(f);
            if (src is not null) copies.Add((src, Path.Combine(helperDir, f)));
            else L($"WARNING: {f} not found in staging.");
        }
        if (copies.Count == 0) { L("No files to copy. Aborting."); return false; }
        var backedUp = new List<(string Dst, string Old)>();
        try
        {
            Directory.CreateDirectory(pluginDir);
            Directory.CreateDirectory(helperDir);
            foreach (var (src, dst) in copies)
            {
                string old = dst + ".old";
                try { if (File.Exists(old)) File.Delete(old); } catch { }
                if (File.Exists(dst))
                {
                    try { File.Move(dst, old); backedUp.Add((dst, old)); }
                    catch (IOException ex) { L($"  could not move {Path.GetFileName(dst)} → .old ({ex.Message})"); }
                }
                if (!CopyWithRetry(src, dst, TimeSpan.FromSeconds(15), L))
                    throw new IOException($"Failed to copy {Path.GetFileName(dst)}");
                L($"  Replaced {Path.GetFileName(dst)}");
            }
            foreach (var (_, old) in backedUp) { try { File.Delete(old); } catch { } }
            return true;
        }
        catch (Exception ex)
        {
            L($"Replacement failed ({ex.Message}); rolling back.");
            foreach (var (dst, old) in backedUp)
            { try { if (File.Exists(old)) File.Move(old, dst, true); } catch { } }
            return false;
        }
    }

    internal static int RunRelaunchPlan(string planPath, string? helperInstallDir = null, Action<string>? report = null)
    {
        void L(string m) { Log(m); report?.Invoke(m); }
        RelaunchPlan? plan = RelaunchPlan.Load(planPath);
        if (plan is null) { L($"Resume: could not load plan from '{planPath}'."); return 0; }
        L($"Resume: plan has host '{plan.HostExe}' (old pid {plan.HostPid}) + {plan.Clients.Count} client(s).");
        CleanupOldFiles(helperInstallDir ?? AppDomain.CurrentDomain.BaseDirectory, L);
        if (string.IsNullOrWhiteSpace(plan.HostExe) || !File.Exists(plan.HostExe)) { L($"Resume: host exe not found: '{plan.HostExe}'."); return 0; }
        ProcessStartInfo hostPsi = new(plan.HostExe) { UseShellExecute = false, CreateNoWindow = false, WorkingDirectory = Path.GetDirectoryName(plan.HostExe) ?? "" };
        foreach (var a in plan.HostArgs) hostPsi.ArgumentList.Add(a);
        Process? hostProc = null;
        try { hostProc = Process.Start(hostPsi); } catch (Exception ex) { L($"Resume: failed to spawn host: {ex.Message}"); return 0; }
        if (hostProc is null) { L("Resume: Process.Start returned null for host."); return 0; }
        int newHostPid = hostProc.Id;
        hostProc.Dispose();
        L($"Resume: host spawned with new pid {newHostPid}.");
        WaitForHostReady(newHostPid, TimeSpan.FromSeconds(45), L);
        foreach (var client in plan.Clients)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(client.Exe) || !File.Exists(client.Exe)) { L($"Resume: client exe not found: '{client.Exe}' (old pid {client.Pid}); skipping."); continue; }
                List<string> newArgs = ReplaceHostPid(client.Args, newHostPid);
                ProcessStartInfo clientPsi = new(client.Exe) { UseShellExecute = false, CreateNoWindow = false, WorkingDirectory = Path.GetDirectoryName(client.Exe) ?? "" };
                foreach (var a in newArgs) clientPsi.ArgumentList.Add(a);
                Process? spawned = Process.Start(clientPsi);
                L($"Resume: client {client.Pid} → new pid {spawned?.Id} ({GetAccountName(newArgs)})");
                spawned?.Dispose();
            }
            catch (Exception ex) { L($"Resume: failed to spawn client {client.Pid}: {ex.Message}"); }
        }
        try { File.Delete(planPath); } catch { }
        return newHostPid;
    }

    internal static bool WaitForLockRelease(string path, TimeSpan timeout)
    {
        if (!File.Exists(path)) return true;
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try { using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; }
            catch (FileNotFoundException) { return true; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Thread.Sleep(200);
        }
        return false;
    }

    internal static bool CopyWithRetry(string src, string dst, TimeSpan timeout, Action<string>? report = null)
    {
        void L(string m) { Log(m); report?.Invoke(m); }
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try { File.Copy(src, dst, true); return true; }
            catch (IOException ex)          { L($"  copy retry ({Path.GetFileName(dst)}): {ex.Message}"); }
            catch (UnauthorizedAccessException ex) { L($"  copy retry ({Path.GetFileName(dst)}): {ex.Message}"); }
            Thread.Sleep(250);
        }
        try { File.Copy(src, dst, true); return true; }
        catch (Exception ex) { L($"  copy FAILED ({Path.GetFileName(dst)}): {ex.Message}"); return false; }
    }

    internal static void CleanupOldFiles(string dir, Action<string>? report = null)
    {
        void L(string m) { Log(m); report?.Invoke(m); }
        try { foreach (string f in Directory.GetFiles(dir, "*.old")) { try { File.Delete(f); L($"  cleanup: deleted {Path.GetFileName(f)}"); } catch { } } }
        catch { }
    }

    internal static string? GetAssemblyVersion(string path)
    {
        try { return AssemblyName.GetAssemblyName(path).Version?.ToString(); }
        catch { return null; }
    }

    internal static void WaitForHostReady(int hostPid, TimeSpan timeout, Action<string>? report = null)
    {
        void L(string m) { Log(m); report?.Invoke(m); }
        DateTime deadline = DateTime.UtcNow + timeout;
        try
        {
            using var host = Process.GetProcessById(hostPid);
            while (DateTime.UtcNow < deadline)
            {
                try { host.Refresh(); } catch { break; }
                if (host.HasExited) { L($"Resume: host pid {hostPid} exited before ready."); return; }
                if (host.MainWindowHandle != IntPtr.Zero) { L($"Resume: host window handle 0x{host.MainWindowHandle:X} detected; settle 3s."); Thread.Sleep(3000); return; }
                Thread.Sleep(500);
            }
            L($"Resume: host window not detected within {timeout.TotalSeconds}s; proceeding after 2s buffer.");
            Thread.Sleep(2000);
        }
        catch (Exception ex) { L($"Resume: WaitForHostReady failed: {ex.Message}"); }
    }

    internal static List<string> ReplaceHostPid(List<string> args, int newHostPid)
    {
        var result = new List<string>(args.Count);
        bool found = false;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].Equals("--host-pid", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                result.Add("--host-pid");
                result.Add(newHostPid.ToString());
                i++;
                found = true;
            }
            else result.Add(args[i]);
        }
        if (!found) { result.Add("--host-pid"); result.Add(newHostPid.ToString()); }
        return result;
    }

    private static void RunTrayIcon(ManualResetEventSlim shutdown)
    {
        try
        {
            Icon? icon = null;
            try { icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
            if (icon == null) icon = SystemIcons.Application;
            NotifyIcon tray = new() { Icon = icon, Text = "Lifeline Helper is running", Visible = true };
            ContextMenuStrip menu = new();
            menu.Items.Add(new ToolStripMenuItem("Lifeline Helper") { Enabled = false, Font = new Font("Segoe UI", 9f, FontStyle.Bold) });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open Log Window", null, (_, _) => SendOpenLogRequest());
            menu.Items.Add("Open Plugin Settings", null, (_, _) => SendOpenSettingsRequest());
            menu.Items.Add("Open Install Folder", null, (_, _) => { try { Process.Start("explorer.exe", AppDomain.CurrentDomain.BaseDirectory); } catch { } });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, _) => { tray.Visible = false; shutdown.Set(); Application.Exit(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (_, _) => SendOpenLogRequest();
            tray.ShowBalloonTip(3000, "Lifeline Helper", "Running in the background.", ToolTipIcon.Info);
            Task.Run(async () => { while (!shutdown.IsSet) await Task.Delay(500); if (tray != null) { tray.Visible = false; tray.Dispose(); } Application.Exit(); });
            Application.Run();
        }
        catch (Exception ex) { Log($"Tray icon failed: {ex.Message}"); }
    }

    private static void SendOpenLogRequest()
    {
        try { string dir = LifelineDir(); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, $"openlog.{Guid.NewGuid():N}.request"), DateTime.UtcNow.ToString("O")); } catch { }
    }

    private static void SendOpenSettingsRequest()
    {
        try { string dir = LifelineDir(); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, $"opensettings.{Guid.NewGuid():N}.request"), DateTime.UtcNow.ToString("O")); } catch { }
    }

    private static string LifelineDir() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VibeSkua", "lifeline");

    private static void WriteVersionFile()
    {
        try
        {
            string version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? typeof(Program).Assembly.GetName().Version?.ToString() ?? "unknown";
            string json = JsonSerializer.Serialize(new { version, pid = Environment.ProcessId, startedAt = DateTime.UtcNow.ToString("O") });
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            foreach (string root in new[] { "VibeSkua", "Skua" }) { try { string dir = Path.Combine(appData, root, "lifeline"); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "helper.version"), json); } catch { } }
        }
        catch { }
    }

    private static void ProcessPending(string dir)
    {
        foreach (string file in Directory.EnumerateFiles(dir, "*.restart.processing")) { try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > StaleProcessingAge) File.Delete(file); } catch { } }
        foreach (string file in Directory.EnumerateFiles(dir, "*.restart.json"))
        {
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > StaleProcessingAge)
                {
                    string failedPath = file + ".failed";
                    try { File.Move(file, failedPath, overwrite: true); } catch { File.Delete(file); }
                }
            }
            catch { }
        }
        foreach (string file in Directory.EnumerateFiles(dir, "*.restart.json")) { if (File.Exists(file)) _ = Task.Run(() => ProcessRequest(file)); }
    }

    private static void ProcessRequest(string path)
    {
        string normalizedPath = Path.GetFullPath(path);
        if (!File.Exists(normalizedPath)) return;
        if (!ActiveFiles.TryAdd(normalizedPath, 0)) return;

        string processing = normalizedPath + ".processing";
        try
        {
            bool claimed = false;
            for (int attempt = 0; attempt < 60; attempt++)
            {
                try { File.Move(normalizedPath, processing); claimed = true; break; }
                catch (FileNotFoundException) { return; }
                catch (IOException) { if (attempt < 59) Thread.Sleep(100); }
                catch (Exception ex) { Log($"claim failed: {ex.Message}"); return; }
            }
            if (!claimed) { Log($"could not claim {Path.GetFileName(normalizedPath)} after 60 attempts."); return; }

            bool keep = false;
            try
            {
                RestartRequest? req;
                try { req = JsonSerializer.Deserialize<RestartRequest>(File.ReadAllText(processing)); }
                catch (Exception ex) { Log($"parse failed: {ex.Message}"); return; }
                if (req is null) { Log("empty request"); return; }

                string scriptName = string.IsNullOrWhiteSpace(req.LoadedScript) ? "(none)" : Path.GetFileName(req.LoadedScript);
                Log($"Request: {req.Username} ({req.Reason}) | action={req.Action} | PID: {req.Pid} | Script: {scriptName} (Running: {req.ScriptWasRunning})");

                if (req.Action.Equals("update", StringComparison.OrdinalIgnoreCase))
                {
                    PerformUpdate(req, processing);
                    return;
                }

                if (string.Equals(req.Action, "give-up", StringComparison.OrdinalIgnoreCase)) { Log($"GIVE-UP for {req.Username}: {req.Reason}. Not restarting."); return; }

                if (req.Pid > 0 && !WaitForExit(req.Pid)) { keep = true; return; }

                if (string.IsNullOrWhiteSpace(req.Exe) || !File.Exists(req.Exe)) { Log($"exe not found: '{req.Exe}' — cannot restart"); return; }

                WaitForNetwork(req);

                List<string> args = BuildRelaunchArgs(req);
                ProcessStartInfo psi = new(req.Exe) { UseShellExecute = false, CreateNoWindow = false, WorkingDirectory = Path.GetDirectoryName(req.Exe) ?? "" };
                foreach (string a in args) psi.ArgumentList.Add(a);
                Log($"  Relaunch args: {RedactArgs(args)}");
                Process? spawned = Process.Start(psi);
                Log($"spawned {req.Exe} (new pid {spawned?.Id})");
            }
            finally
            {
                try
                {
                    if (keep && File.Exists(processing)) File.Move(processing, normalizedPath, overwrite: true);
                    else if (File.Exists(processing)) File.Delete(processing);
                }
                catch { }
            }
        }
        finally { ActiveFiles.TryRemove(normalizedPath, out _); }
    }

    private static void WaitForNetwork(RestartRequest req)
    {
        if (req.PingWaitMaxSec <= 0 || string.IsNullOrWhiteSpace(req.PingTarget)) return;
        int intervalSec = req.PingIntervalSec > 0 ? req.PingIntervalSec : 5;
        int timeoutMs   = req.PingTimeoutMs   > 0 ? req.PingTimeoutMs   : 2000;
        DateTime deadline = DateTime.UtcNow.AddSeconds(req.PingWaitMaxSec);
        while (DateTime.UtcNow < deadline)
        {
            try { using Ping p = new(); PingReply reply = p.Send(req.PingTarget!, timeoutMs); if (reply.Status == IPStatus.Success) { Log($"Ping {req.PingTarget}: OK"); return; } }
            catch { }
            try { Thread.Sleep(TimeSpan.FromSeconds(intervalSec)); } catch { return; }
        }
    }

    internal static List<string> BuildRelaunchArgs(RestartRequest req)
    {
        List<string> others = new();
        for (int i = 0; i < req.Args.Length; i++)
        {
            string a = req.Args[i];
            switch (a)
            {
                case "--run-script": if (i + 1 < req.Args.Length) { others.Add(a); others.Add(req.Args[++i]); } break;
                case "--load-script": if (i + 1 < req.Args.Length) { others.Add(a); others.Add(req.Args[++i]); } break;
                case "--script-options-storage": if (i + 1 < req.Args.Length) { others.Add(a); others.Add(req.Args[++i]); } break;
                default: others.Add(a); break;
            }
        }
        if (!others.Contains("--lifeline-restart")) others.Add("--lifeline-restart");
        return others;
    }

    private static bool WaitForExit(int pid)
    {
        try
        {
            using Process old = Process.GetProcessById(pid);
            Log($"Waiting for client (PID {pid}) to exit...");
            if (old.WaitForExit((int)PidDeathTimeout.TotalMilliseconds)) { Log("Client exited cleanly."); return true; }
            Log("Client did not exit within timeout — attempting kill.");
            try { old.Kill(entireProcessTree: true); if (old.WaitForExit(5000)) { Log("Client killed."); return true; } } catch { }
            return false;
        }
        catch (ArgumentException) { Log($"Client PID {pid} already gone."); return true; }
        catch { return false; }
    }

    internal static void Log(string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [HELPER] {message}";
        lock (LogLock)
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!); File.AppendAllText(LogPath, line + Environment.NewLine); }
            catch { }
            try { Console.WriteLine(line); } catch { }
        }
    }
}
