using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;

namespace LifelineHelper;

internal enum UpdatePhase
{
    None = 0,
    Download = 1,
    Verify = 2,
    CloseClients = 3,
    ReplaceFiles = 4,
    Relaunch = 5,
}

internal enum UpdateEventKind
{
    Started,
    Detail,
    Completed,
    Failed,
    Finished,
}

internal sealed class UpdateEvent
{
    public UpdateEventKind Kind { get; init; }
    public UpdatePhase Phase { get; init; }
    public string Message { get; init; } = "";
    public int Progress { get; init; }
    public int ExitCode { get; init; }

    public static UpdateEvent Started(UpdatePhase phase, string message, int progress) => new()
    {
        Kind = UpdateEventKind.Started,
        Phase = phase,
        Message = message,
        Progress = progress,
    };

    public static UpdateEvent Detail(UpdatePhase phase, string message) => new()
    {
        Kind = UpdateEventKind.Detail,
        Phase = phase,
        Message = message,
    };

    public static UpdateEvent Completed(UpdatePhase phase, string message, int progress) => new()
    {
        Kind = UpdateEventKind.Completed,
        Phase = phase,
        Message = message,
        Progress = progress,
    };

    public static UpdateEvent Failed(UpdatePhase phase, string message) => new()
    {
        Kind = UpdateEventKind.Failed,
        Phase = phase,
        Message = message,
    };

    public static UpdateEvent Finished(bool success, int exitCode, string message) => new()
    {
        Kind = UpdateEventKind.Finished,
        Phase = UpdatePhase.None,
        Message = message,
        Progress = success ? 100 : 0,
        ExitCode = exitCode,
    };
}

internal sealed class UpdateWindow : Form
{
    private readonly string? _requestPath;
    private readonly bool _preview;
    private readonly bool _previewFailure;

    private readonly HeaderPanel _header;
    private readonly StepperPanel _stepper;
    private readonly LogPanel _log;
    private readonly FooterPanel _footer;

    private readonly System.Windows.Forms.Timer _animationTimer;
    private readonly System.Windows.Forms.Timer _elapsedTimer;
    private readonly System.Windows.Forms.Timer _autoCloseTimer;

    private DateTime _startedAt;
    private UpdatePhase _currentPhase = UpdatePhase.None;
    private string? _failureMessage;
    private bool _started;
    private bool _working = true;
    private bool _finished;
    private int _autoCloseLeft;

    public UpdateWindow(string? requestPath, bool preview = false, bool previewFailure = false)
    {
        _requestPath = requestPath;
        _preview = preview;
        _previewFailure = previewFailure && preview;

        // Must run before any panel/textbox is constructed: their colors are read
        // from UpdateTheme in field initializers and constructors.
        UpdateTheme.Apply(UpdatePalette.Resolve(requestPath));

        Text = "Lifeline Update";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        TopMost = true;
        ClientSize = new Size(640, 420);
        BackColor = UpdateTheme.Border;
        Padding = new Padding(1);
        DoubleBuffered = true;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }

        _header = new HeaderPanel { Dock = DockStyle.Fill };
        _header.VersionText = ResolveVersionLabel(requestPath, preview);
        _header.SetStatus(_preview ? "PREVIEW" : "WORKING", _preview ? UpdateTheme.Warn : UpdateTheme.Accent, true);

        _stepper = new StepperPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 14, 0) };
        _stepper.SetStep(0, UpdateStepState.Done, "package downloaded");
        _stepper.SetStep(1, UpdateStepState.Done, "version verified");

        _log = new LogPanel { Dock = DockStyle.Fill };
        _footer = new FooterPanel { Dock = DockStyle.Fill };
        _footer.SetProgress(0, UpdateTheme.Accent);
        _footer.SetCloseEnabled(false);

        _footer.ViewLogClicked += OpenLog;
        _footer.CloseClicked += () =>
        {
            if (_finished) Close();
        };

        BuildLayout();

        _animationTimer = new System.Windows.Forms.Timer { Interval = 90 };
        _animationTimer.Tick += (_, _) =>
        {
            _stepper.SpinnerAngle = (_stepper.SpinnerAngle + 28) % 360;
            _header.PulsePhase++;
            _stepper.Invalidate();
            _header.Invalidate();
        };

        _elapsedTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _elapsedTimer.Tick += (_, _) =>
        {
            TimeSpan elapsed = DateTime.UtcNow - _startedAt;
            string text = elapsed.TotalHours >= 1
                ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00} elapsed"
                : $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00} elapsed";
            _footer.SetLeftText(text);
        };

        _autoCloseTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _autoCloseTimer.Tick += (_, _) => OnAutoCloseTick();

        Shown += (_, _) => StartWork();
    }

    public static int ShowPreview(bool failure)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using UpdateWindow window = new(null, preview: true, previewFailure: failure);
        Application.Run(window);
        return UpdateWorker.ExitCode;
    }

    private void BuildLayout()
    {
        TableLayoutPanel root = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = UpdateTheme.Background,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));

        BufferedPanel body = new()
        {
            Dock = DockStyle.Fill,
            BackColor = UpdateTheme.Background,
            Padding = new Padding(20, 14, 20, 14),
        };

        TableLayoutPanel bodyLayout = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UpdateTheme.Background,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        bodyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        bodyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bodyLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bodyLayout.Controls.Add(_stepper, 0, 0);
        bodyLayout.Controls.Add(_log, 1, 0);
        body.Controls.Add(bodyLayout);

        root.Controls.Add(_header, 0, 0);
        root.Controls.Add(body, 0, 1);
        root.Controls.Add(_footer, 0, 2);
        Controls.Add(root);
    }

    private void StartWork()
    {
        if (_started) return;
        _started = true;
        _startedAt = DateTime.UtcNow;

        _animationTimer.Start();
        _elapsedTimer.Start();
        _footer.SetLeftText("00:00 elapsed");

        _log.AppendNotice(_preview
            ? "Preview mode — no files are being changed."
            : "Update helper started.");
        _log.AppendLine(Now(), "download", "Update package downloaded.", UpdateTheme.Success, UpdateTheme.Muted);
        _log.AppendLine(Now(), "verify", "Version and file hashes verified.", UpdateTheme.Success, UpdateTheme.Muted);

        if (_preview)
        {
            _ = RunPreviewAsync();
            return;
        }

        Thread worker = new(() =>
        {
            try
            {
                UpdateWorker.Apply(_requestPath!, Post);
            }
            catch (Exception ex)
            {
                Program.Log($"Update window caught an unhandled error: {ex}");
                Post(UpdateEvent.Failed(_currentPhase, $"Unexpected update error: {ex.Message}"));
                Post(UpdateEvent.Finished(false, 2, "Update failed."));
            }
        })
        { IsBackground = true, Name = "LifelineUpdateWorker" };
        worker.Start();
    }

    private async Task RunPreviewAsync()
    {
        try
        {
            await Task.Delay(1000);
            HandleEvent(UpdateEvent.Started(UpdatePhase.CloseClients, "Closing VibeSkua and Skua clients...", 18));

            await Task.Delay(600);
            HandleEvent(UpdateEvent.Detail(UpdatePhase.CloseClients, "  round 1: VibeSkua pid 4820"));
            await Task.Delay(600);
            HandleEvent(UpdateEvent.Detail(UpdatePhase.CloseClients, "  round 2: no managed VibeSkua processes remain"));
            await Task.Delay(500);
            HandleEvent(UpdateEvent.Completed(UpdatePhase.CloseClients, "2 clients closed.", 36));

            await Task.Delay(500);
            HandleEvent(UpdateEvent.Started(UpdatePhase.ReplaceFiles, "Replacing plugin and helper files...", 50));
            await Task.Delay(500);
            HandleEvent(UpdateEvent.Detail(UpdatePhase.ReplaceFiles, "  Replaced Lifeline.dll"));
            await Task.Delay(300);
            HandleEvent(UpdateEvent.Detail(UpdatePhase.ReplaceFiles, "  Replaced LifelineHelper.exe"));
            await Task.Delay(700);

            if (_previewFailure)
            {
                HandleEvent(UpdateEvent.Detail(UpdatePhase.ReplaceFiles,
                    "  copy retry (LifelineHelper.exe): the process cannot access the file"));
                await Task.Delay(500);
                HandleEvent(UpdateEvent.Failed(UpdatePhase.ReplaceFiles,
                    "File replacement failed (access denied). Previous files were restored."));
                HandleEvent(UpdateEvent.Finished(false, 4, "Update failed."));
                return;
            }

            HandleEvent(UpdateEvent.Detail(UpdatePhase.ReplaceFiles, "  Replaced LifelineHelper.deps.json"));
            HandleEvent(UpdateEvent.Completed(UpdatePhase.ReplaceFiles, "5 files replaced.", 72));

            await Task.Delay(500);
            HandleEvent(UpdateEvent.Started(UpdatePhase.Relaunch, "Relaunching VibeSkua...", 84));
            await Task.Delay(900);
            HandleEvent(UpdateEvent.Detail(UpdatePhase.Relaunch, "Host spawned; waiting for the main window..."));
            await Task.Delay(900);
            HandleEvent(UpdateEvent.Detail(UpdatePhase.Relaunch, "2 clients relaunched."));
            await Task.Delay(500);
            HandleEvent(UpdateEvent.Completed(UpdatePhase.Relaunch, "VibeSkua relaunched.", 100));
            HandleEvent(UpdateEvent.Finished(true, 0, "Update complete."));
        }
        catch (Exception ex)
        {
            HandleEvent(UpdateEvent.Failed(_currentPhase, $"Preview error: {ex.Message}"));
            HandleEvent(UpdateEvent.Finished(false, 2, "Preview failed."));
        }
    }

    private void Post(UpdateEvent evt)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(new Action(() => HandleEvent(evt))); } catch { }
    }

    private void HandleEvent(UpdateEvent evt)
    {
        if (IsDisposed) return;

        switch (evt.Kind)
        {
            case UpdateEventKind.Started:
            {
                _currentPhase = evt.Phase;
                int index = StepIndex(evt.Phase);
                if (index >= 0)
                    _stepper.SetStep(index, UpdateStepState.Active, evt.Message);

                if (evt.Progress > 0)
                    _footer.SetProgress(evt.Progress, UpdateTheme.Accent);
                _footer.SetStatus(evt.Message, UpdateTheme.Muted);
                _log.AppendLine(Now(), PhaseTag(evt.Phase), evt.Message, PhaseColor(evt.Phase), UpdateTheme.Text);
                break;
            }

            case UpdateEventKind.Detail:
            {
                Color tagColor = evt.Message.TrimStart().StartsWith("WARNING", StringComparison.OrdinalIgnoreCase)
                    ? UpdateTheme.Warn
                    : PhaseColor(evt.Phase);
                Color textColor = evt.Message.TrimStart().StartsWith("WARNING", StringComparison.OrdinalIgnoreCase)
                    ? UpdateTheme.Warn
                    : UpdateTheme.Muted;
                _log.AppendLine(Now(), PhaseTag(evt.Phase), evt.Message, tagColor, textColor);
                break;
            }

            case UpdateEventKind.Completed:
            {
                int index = StepIndex(evt.Phase);
                if (index >= 0)
                    _stepper.SetStep(index, UpdateStepState.Done, evt.Message);

                if (evt.Progress > 0)
                    _footer.SetProgress(evt.Progress, UpdateTheme.Accent);
                _footer.SetStatus(evt.Message, UpdateTheme.Muted);
                _log.AppendLine(Now(), PhaseTag(evt.Phase), evt.Message, UpdateTheme.Success, UpdateTheme.Muted);
                break;
            }

            case UpdateEventKind.Failed:
            {
                _currentPhase = evt.Phase;
                _failureMessage = evt.Message;
                int index = StepIndex(evt.Phase);
                if (index >= 0)
                    _stepper.SetStep(index, UpdateStepState.Failed, evt.Message);

                _header.SetStatus("FAILED", UpdateTheme.Error, false);
                _footer.SetProgress(Math.Max(_footer.Progress, 1), UpdateTheme.Error);
                _footer.SetStatus("Update failed — details in live output.", UpdateTheme.Error);
                _log.AppendLine(Now(), "error", evt.Message, UpdateTheme.Error, UpdateTheme.Text);
                break;
            }

            case UpdateEventKind.Finished:
                if (evt.ExitCode == 0)
                    CompleteSuccess();
                else
                    CompleteFailure(evt.ExitCode, evt.Message);
                break;
        }
    }

    private void CompleteSuccess()
    {
        if (_finished) return;
        _finished = true;
        _working = false;
        _animationTimer.Stop();
        _elapsedTimer.Stop();
        UpdateWorker.ExitCode = 0;

        _stepper.SetAllDone();
        _header.SetStatus("COMPLETE", UpdateTheme.Success, false);
        _footer.SetProgress(100, UpdateTheme.Success);
        _footer.SetCloseEnabled(true);
        _log.AppendLine(Now(), "done", "Update complete. Closing automatically...", UpdateTheme.Success, UpdateTheme.Text);

        _autoCloseLeft = 8;
        UpdateAutoCloseStatus();
        _autoCloseTimer.Start();
    }

    private void CompleteFailure(int exitCode, string message)
    {
        if (_finished) return;
        _finished = true;
        _working = false;
        _animationTimer.Stop();
        _elapsedTimer.Stop();
        UpdateWorker.ExitCode = exitCode == 0 ? 2 : exitCode;

        _header.SetStatus("FAILED", UpdateTheme.Error, false);
        _footer.SetCloseEnabled(true);

        if (string.IsNullOrWhiteSpace(_failureMessage))
        {
            _failureMessage = message;
            int index = StepIndex(_currentPhase);
            if (index >= 0)
                _stepper.SetStep(index, UpdateStepState.Failed, message);
            _footer.SetStatus("Update failed — details in live output.", UpdateTheme.Error);
            _log.AppendLine(Now(), "error", message, UpdateTheme.Error, UpdateTheme.Text);
        }
    }

    private void OnAutoCloseTick()
    {
        if (!_finished)
        {
            _autoCloseTimer.Stop();
            return;
        }

        _autoCloseLeft--;
        if (_autoCloseLeft <= 0)
        {
            _autoCloseTimer.Stop();
            Close();
            return;
        }

        UpdateAutoCloseStatus();
    }

    private void UpdateAutoCloseStatus()
    {
        _footer.SetStatus($"Update complete. Closing in {_autoCloseLeft}s...", UpdateTheme.Success);
    }

    private void OpenLog()
    {
        try
        {
            string logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "VibeSkua", "lifeline", "helper.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            if (!File.Exists(logPath)) File.WriteAllText(logPath, "");
            Process.Start(new ProcessStartInfo
            {
                FileName = "notepad.exe",
                Arguments = $"\"{logPath}\"",
                UseShellExecute = true,
            });
        }
        catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_working)
        {
            e.Cancel = true;
            return;
        }

        _animationTimer.Stop();
        _elapsedTimer.Stop();
        _autoCloseTimer.Stop();
        base.OnFormClosing(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int preference = UpdateNative.DWMWCP_ROUND;
            UpdateNative.DwmSetWindowAttribute(
                Handle,
                UpdateNative.DWMWA_WINDOW_CORNER_PREFERENCE,
                ref preference,
                sizeof(int));
        }
        catch { }
    }

    private static int StepIndex(UpdatePhase phase) => phase switch
    {
        UpdatePhase.Download => 0,
        UpdatePhase.Verify => 1,
        UpdatePhase.CloseClients => 2,
        UpdatePhase.ReplaceFiles => 3,
        UpdatePhase.Relaunch => 4,
        _ => -1,
    };

    private static string PhaseTag(UpdatePhase phase) => phase switch
    {
        UpdatePhase.Download => "download",
        UpdatePhase.Verify => "verify",
        UpdatePhase.CloseClients => "clients",
        UpdatePhase.ReplaceFiles => "files",
        UpdatePhase.Relaunch => "relaunch",
        _ => "info",
    };

    private static Color PhaseColor(UpdatePhase phase) => phase switch
    {
        UpdatePhase.CloseClients => UpdateTheme.Warn,
        UpdatePhase.ReplaceFiles => UpdateTheme.Accent,
        UpdatePhase.Relaunch => UpdateTheme.Success,
        UpdatePhase.Download or UpdatePhase.Verify => UpdateTheme.Accent,
        _ => UpdateTheme.Accent,
    };

    private static string Now() => DateTime.Now.ToString("HH:mm:ss");

    private static string ResolveVersionLabel(string? requestPath, bool preview)
    {
        string current = "?";
        try
        {
            Version? version = Assembly.GetExecutingAssembly().GetName().Version;
            if (version is not null)
                current = $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }
        catch { }

        if (preview)
            return $"v{current} preview";

        try
        {
            if (requestPath is not null && File.Exists(requestPath))
            {
                RestartRequest? req = JsonSerializer.Deserialize<RestartRequest>(File.ReadAllText(requestPath));
                if (req?.StagingDir is not null)
                {
                    string manifestPath = Path.Combine(req.StagingDir, "version.json");
                    if (File.Exists(manifestPath))
                    {
                        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                        if (doc.RootElement.TryGetProperty("version", out JsonElement value)
                            && value.ValueKind == JsonValueKind.String)
                        {
                            return $"v{current} → v{value.GetString()}";
                        }
                    }
                }
            }
        }
        catch { }

        return $"v{current}";
    }
}
