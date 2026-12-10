using System.Diagnostics;
using System.Drawing;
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
        Application.Run(new UpdateProgressWindow(requestPath));
    }

    internal static int Apply(string requestPath, Action<string> report)
    {
        void Step(string m) { Program.Log(m); report(m); }

        Mutex mutex;
        bool mine;
        try { mutex = new Mutex(true, @"Global\LifelineUpdaterMutex", out mine); }
        catch (AbandonedMutexException) { mutex = new Mutex(false, @"Global\LifelineUpdaterMutex", out _); mine = true; }

        using (mutex)
        {
            if (!mine) { Step("Another update is already running."); return 1; }

            try
            {
                RestartRequest? req;
                try { req = JsonSerializer.Deserialize<RestartRequest>(File.ReadAllText(requestPath)); }
                catch (Exception ex) { Step($"Bad request: {ex.Message}"); return 2; }

                if (req?.StagingDir is null || !Directory.Exists(req.StagingDir))
                {
                    Step("Staging folder missing — aborting (nothing changed).");
                    return 2;
                }

                Step($"Applying update from {req.StagingDir}");

                RelaunchPlan plan = Program.BuildPlanFromRegistry(req, req.StagingDir);
                Step($"Plan: host='{Path.GetFileName(plan.HostExe)}', {plan.Clients.Count} client(s).");
                foreach (var c in plan.Clients)
                    Step($"  client {c.Pid} ({Program.GetAccountName(c.Args)}): {Path.GetFileName(c.Exe)}");

                SweepOldTempCopies();

                Step("Closing VibeSkua / Skua clients...");
                Program.KillAllVibeSkua(Step);

                Step("Stopping resident helper...");
                Program.KillByName("LifelineHelper", Step);

                Step("Replacing plugin + helper files...");
                string pluginDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "VibeSkua", "plugins");
                string helperDir = Path.Combine(pluginDir, "Lifeline");
                bool ok = Program.CopyFiles(req.StagingDir, pluginDir, helperDir, Step);

                try { Directory.Delete(req.StagingDir, true); } catch { }
                try { File.Delete(requestPath); } catch { }

                string planPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "VibeSkua", "lifeline", "relaunch-plan.json");
                try { plan.Save(planPath); }
                catch (Exception ex)
                {
                    Step($"CRITICAL: could not write relaunch plan: {ex.Message}");
                    return 2;
                }

                Step("Relaunching host + clients...");
                int newHostPid = Program.RunRelaunchPlan(planPath, helperDir, Step);

                if (newHostPid > 0 && !Program.IsHelperProcessRunning())
                {
                    Step("Starting new helper...");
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
                            Step($"  spawned LifelineHelper.exe (--host-pid {newHostPid})");
                        }
                    }
                    catch (Exception ex) { Step($"  helper start failed: {ex.Message}"); }
                }

                try { Directory.Delete(ClientsDir, true); } catch { }

                if (ok && newHostPid > 0) { Step("Update complete."); return 0; }
                if (!ok) Step("Update finished with file copy errors.");
                if (newHostPid <= 0) Step("Update finished but host was NOT relaunched.");
                return ok ? 3 : 4;
            }
            catch (Exception ex)
            {
                Step($"FATAL: {ex}");
                return 2;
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

internal sealed class UpdateProgressWindow : Form
{
    private readonly string _requestPath;
    private readonly Label _status;
    private readonly ProgressBar _bar;
    private readonly ListBox _steps;
    private readonly Button _openLog;
    private readonly Button _close;
    private bool _working = true;

    public UpdateProgressWindow(string requestPath)
    {
        _requestPath = requestPath;

        Text = "Lifeline Update";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        ClientSize = new Size(480, 380);
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }

        _status = new Label
        {
            Text = "Starting update...",
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Padding = new Padding(8, 6, 8, 0),
        };

        _bar = new ProgressBar
        {
            Style = ProgressBarStyle.Marquee,
            MarqueeAnimationSpeed = 30,
            Dock = DockStyle.Fill,
            Margin = new Padding(8, 4, 8, 4),
        };

        _steps = new ListBox
        {
            Dock = DockStyle.Fill,
            IntegralHeight = false,
            HorizontalScrollbar = true,
            Font = new Font("Consolas", 9f),
            Margin = new Padding(8, 4, 8, 4),
        };

        _openLog = new Button { Text = "Open Log", Enabled = false, Width = 100 };
        _openLog.Click += (_, _) =>
        {
            try
            {
                string log = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "VibeSkua", "lifeline", "helper.log");
                Process.Start(new ProcessStartInfo("notepad.exe", log) { UseShellExecute = true });
            }
            catch { }
        };

        _close = new Button { Text = "Close", Enabled = false, Width = 100 };
        _close.Click += (_, _) => Close();

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8, 4, 8, 6),
        };
        buttons.Controls.Add(_close);
        buttons.Controls.Add(_openLog);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        layout.Controls.Add(_status, 0, 0);
        layout.Controls.Add(_bar, 0, 1);
        layout.Controls.Add(_steps, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);

        Shown += (_, _) =>
        {
            Thread worker = new(() =>
            {
                int code = UpdateWorker.Apply(_requestPath, Report);
                try { BeginInvoke(new Action(() => Finish(code))); } catch { }
            })
            { IsBackground = true };
            worker.Start();
        };
    }

    private void Report(string step)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                _steps.Items.Add(step);
                _steps.TopIndex = _steps.Items.Count - 1;
                _status.Text = step;
            }));
        }
        catch { }
    }

    private void Finish(int code)
    {
        _working = false;
        UpdateWorker.ExitCode = code;
        _bar.Style = ProgressBarStyle.Blocks;
        _bar.Value = 100;
        _close.Enabled = true;
        _openLog.Enabled = true;

        if (code == 0)
        {
            _status.Text = "Update complete — clients restarted.";
            _status.ForeColor = Color.FromArgb(22, 163, 74);
            var timer = new System.Windows.Forms.Timer { Interval = 5000 };
            timer.Tick += (_, _) => { timer.Stop(); Close(); };
            timer.Start();
        }
        else
        {
            _status.Text = "Update finished with a problem — details below.";
            _status.ForeColor = Color.Firebrick;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_working) e.Cancel = true;
        base.OnFormClosing(e);
    }
}
