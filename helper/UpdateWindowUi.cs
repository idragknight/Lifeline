using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LifelineHelper;

internal static class UpdateNative
{
    public const int WM_NCLBUTTONDOWN = 0xA1;
    public const int HTCAPTION = 2;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWCP_ROUND = 2;

    [DllImport("user32.dll")]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    public static extern int SetWindowTheme(IntPtr hWnd, string? pszSubAppName, string? pszSubIdList);
}

internal static class UpdateDrawing
{
    public static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        GraphicsPath path = new();
        float diameter = Math.Max(1f, radius * 2f);
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRounded(Graphics g, Color color, RectangleF bounds, float radius)
    {
        using GraphicsPath path = RoundedRect(bounds, radius);
        using SolidBrush brush = new(color);
        g.FillPath(brush, path);
    }

    public static void DrawRounded(Graphics g, Color color, float width, RectangleF bounds, float radius)
    {
        using GraphicsPath path = RoundedRect(bounds, radius);
        using Pen pen = new(color, width);
        g.DrawPath(pen, path);
    }
}

internal class BufferedPanel : Panel
{
    public BufferedPanel()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = UpdateTheme.Background;
    }
}

internal sealed class HeaderPanel : BufferedPanel
{
    private readonly Icon? _icon;
    private string _versionText = "";
    private string _statusText = "WORKING";
    private Color _statusColor = UpdateTheme.Accent;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool StatusWorking { get; set; } = true;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int PulsePhase { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string VersionText { get => _versionText; set { _versionText = value; Invalidate(); } }

    public HeaderPanel()
    {
        AccessibleName = "Lifeline Update";
        try { _icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
    }

    public void SetStatus(string text, Color color, bool working)
    {
        _statusText = text;
        _statusColor = color;
        StatusWorking = working;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && e.Clicks == 1)
        {
            Form? form = FindForm();
            if (form != null)
            {
                UpdateNative.ReleaseCapture();
                UpdateNative.SendMessage(form.Handle, UpdateNative.WM_NCLBUTTONDOWN, UpdateNative.HTCAPTION, 0);
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = Math.Max(1f, Height / 56f);
        int S(int value) => (int)Math.Round(value * s);

        using (SolidBrush bg = new(UpdateTheme.Background))
            g.FillRectangle(bg, ClientRectangle);

        using (Pen border = new(UpdateTheme.Border))
            g.DrawLine(border, 0, Height - 1, Width, Height - 1);

        if (_icon != null)
        {
            try { g.DrawIcon(_icon, new Rectangle(S(20), S(16), S(24), S(24))); }
            catch { DrawFallbackIcon(g, S(20), S(16), S(24), s); }
        }
        else
        {
            DrawFallbackIcon(g, S(20), S(16), S(24), s);
        }

        Rectangle titleRect = new(S(52), 0, Math.Max(0, Width - S(300)), Height);
        TextRenderer.DrawText(g, "Lifeline Update", UpdateTheme.Header, titleRect, UpdateTheme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        int pillH = S(24);
        Size statusSize = TextRenderer.MeasureText(_statusText, UpdateTheme.Label);
        int pillW = statusSize.Width + S(30);
        int pillX = Width - S(20) - pillW;
        int pillY = (Height - pillH) / 2;
        RectangleF pillRect = new(pillX, pillY, pillW, pillH);
        UpdateDrawing.FillRounded(g, Color.FromArgb(32, _statusColor), pillRect, pillH / 2f);
        UpdateDrawing.DrawRounded(g, Color.FromArgb(120, _statusColor), Math.Max(1f, s), pillRect, pillH / 2f);

        int dotX = pillX + S(11);
        int dotY = pillY + pillH / 2;
        int dotR = S(3);
        using (SolidBrush dotBrush = new(_statusColor))
            g.FillEllipse(dotBrush, dotX - dotR, dotY - dotR, dotR * 2, dotR * 2);

        if (StatusWorking)
        {
            int ringR = S(6) + (PulsePhase % 30) / 5;
            using Pen ring = new(Color.FromArgb(Math.Max(20, 120 - (PulsePhase % 30) * 3), _statusColor), Math.Max(1f, s));
            g.DrawEllipse(ring, dotX - ringR, dotY - ringR, ringR * 2, ringR * 2);
        }

        Rectangle statusRect = new(pillX + S(20), pillY, pillW - S(24), pillH);
        TextRenderer.DrawText(g, _statusText, UpdateTheme.Label, statusRect, _statusColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        if (!string.IsNullOrWhiteSpace(_versionText))
        {
            Size versionSize = TextRenderer.MeasureText(_versionText, UpdateTheme.MonoSmall);
            int versionX = pillX - S(16) - versionSize.Width;
            Rectangle versionRect = new(versionX, 0, versionSize.Width + 2, Height);
            TextRenderer.DrawText(g, _versionText, UpdateTheme.MonoSmall, versionRect, UpdateTheme.Muted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private static void DrawFallbackIcon(Graphics g, int x, int y, int size, float s)
    {
        RectangleF rect = new(x, y, size, size);
        UpdateDrawing.FillRounded(g, Color.FromArgb(24, UpdateTheme.Success), rect, 6 * s);
        using Pen pen = new(UpdateTheme.Success, Math.Max(1.5f, 2f * s));
        PointF[] points =
        {
            new(x + size * 0.18f, y + size * 0.52f),
            new(x + size * 0.38f, y + size * 0.52f),
            new(x + size * 0.48f, y + size * 0.22f),
            new(x + size * 0.64f, y + size * 0.78f),
            new(x + size * 0.76f, y + size * 0.52f),
            new(x + size * 0.84f, y + size * 0.52f),
        };
        g.DrawLines(pen, points);
    }
}

internal enum UpdateStepState
{
    Pending,
    Active,
    Done,
    Failed
}

internal sealed class StepperPanel : BufferedPanel
{
    private static readonly string[] Titles =
    {
        "Download",
        "Verify",
        "Close clients",
        "Replace files",
        "Relaunch",
    };

    private readonly UpdateStepState[] _states = new UpdateStepState[5];
    private readonly string[] _details =
    {
        "waiting",
        "waiting",
        "waiting",
        "waiting",
        "waiting",
    };

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SpinnerAngle { get; set; }

    public StepperPanel()
    {
        AccessibleName = "Update plan";
    }

    public UpdateStepState GetState(int index) =>
        index >= 0 && index < _states.Length ? _states[index] : UpdateStepState.Pending;

    public void SetStep(int index, UpdateStepState state, string? detail = null)
    {
        if (index < 0 || index >= _states.Length) return;
        _states[index] = state;
        if (detail != null) _details[index] = detail;
        Invalidate();
    }

    public void SetDetail(int index, string? detail)
    {
        if (index < 0 || index >= _states.Length || string.IsNullOrWhiteSpace(detail)) return;
        _details[index] = detail;
        Invalidate();
    }

    public void SetAllDone()
    {
        for (int i = 0; i < _states.Length; i++)
        {
            _states[i] = UpdateStepState.Done;
            if (_details[i] == "waiting") _details[i] = "complete";
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = Math.Max(1f, Height / 276f);
        int S(int value) => (int)Math.Round(value * s);

        RectangleF panelRect = new(0.5f * s, 0.5f * s, Width - 1.5f * s, Height - 1.5f * s);
        UpdateDrawing.FillRounded(g, UpdateTheme.Panel, panelRect, 8 * s);
        UpdateDrawing.DrawRounded(g, UpdateTheme.Border, Math.Max(1f, s), panelRect, 8 * s);

        Rectangle headerRect = new(S(16), 0, Width - S(24), S(38));
        TextRenderer.DrawText(g, "UPDATE PLAN", UpdateTheme.Label, headerRect, UpdateTheme.Dim,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        using (Pen divider = new(UpdateTheme.Border))
            g.DrawLine(divider, S(16), S(38), Width - S(16), S(38));

        int top = S(48);
        int bottom = S(10);
        int stepHeight = Math.Max(S(38), (Height - top - bottom) / Titles.Length);
        int dotX = S(24);

        for (int i = 0; i < Titles.Length; i++)
        {
            int cy = top + i * stepHeight + stepHeight / 2;
            UpdateStepState state = _states[i];

            if (i < Titles.Length - 1)
            {
                int nextCy = top + (i + 1) * stepHeight + stepHeight / 2;
                Color lineColor = state == UpdateStepState.Done
                    ? Color.FromArgb(95, UpdateTheme.Success)
                    : UpdateTheme.Border;
                using Pen line = new(lineColor, Math.Max(1f, 1.5f * s));
                g.DrawLine(line, dotX, cy + S(9), dotX, nextCy - S(9));
            }

            DrawDot(g, dotX, cy, state, s);

            Color titleColor = state switch
            {
                UpdateStepState.Active => UpdateTheme.Text,
                UpdateStepState.Done => UpdateTheme.Text,
                UpdateStepState.Failed => UpdateTheme.Error,
                _ => UpdateTheme.Muted,
            };

            Color detailColor = state switch
            {
                UpdateStepState.Failed => UpdateTheme.Error,
                UpdateStepState.Active => UpdateTheme.Accent,
                UpdateStepState.Done => UpdateTheme.Muted,
                _ => UpdateTheme.Dim,
            };

            Rectangle titleRect = new(S(44), cy - S(15), Math.Max(0, Width - S(58)), S(18));
            TextRenderer.DrawText(g, Titles[i], UpdateTheme.UiBold, titleRect, titleColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

            Rectangle detailRect = new(S(44), cy + S(2), Math.Max(0, Width - S(58)), S(16));
            TextRenderer.DrawText(g, _details[i], UpdateTheme.UiSmall, detailRect, detailColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }

    private void DrawDot(Graphics g, int x, int y, UpdateStepState state, float s)
    {
        int r = (int)Math.Round(7 * s);
        Rectangle circle = new(x - r, y - r, r * 2, r * 2);

        switch (state)
        {
            case UpdateStepState.Done:
                using (SolidBrush brush = new(UpdateTheme.Success))
                    g.FillEllipse(brush, circle);
                using (Pen check = new(UpdateTheme.Background, Math.Max(1.6f, 2f * s)))
                {
                    g.DrawLines(check, new[]
                    {
                        new PointF(x - r * 0.45f, y + r * 0.02f),
                        new PointF(x - r * 0.10f, y + r * 0.38f),
                        new PointF(x + r * 0.52f, y - r * 0.36f),
                    });
                }
                break;

            case UpdateStepState.Failed:
                using (SolidBrush brush = new(UpdateTheme.Error))
                    g.FillEllipse(brush, circle);
                using (Pen cross = new(UpdateTheme.Background, Math.Max(1.6f, 2f * s)))
                {
                    g.DrawLine(cross, x - r * 0.38f, y - r * 0.38f, x + r * 0.38f, y + r * 0.38f);
                    g.DrawLine(cross, x + r * 0.38f, y - r * 0.38f, x - r * 0.38f, y + r * 0.38f);
                }
                break;

            case UpdateStepState.Active:
                using (SolidBrush brush = new(UpdateTheme.Panel))
                    g.FillEllipse(brush, circle);
                using (Pen ring = new(UpdateTheme.Accent, Math.Max(1.4f, 1.8f * s)))
                    g.DrawEllipse(ring, circle);
                using (Pen arc = new(UpdateTheme.Accent, Math.Max(1.8f, 2.4f * s)))
                {
                    RectangleF arcRect = new(x - r, y - r, r * 2, r * 2);
                    g.DrawArc(arc, arcRect, SpinnerAngle, 110);
                }
                break;

            default:
                using (SolidBrush brush = new(UpdateTheme.Panel))
                    g.FillEllipse(brush, circle);
                using (Pen ring = new(UpdateTheme.Border, Math.Max(1.2f, 1.5f * s)))
                    g.DrawEllipse(ring, circle);
                break;
        }
    }
}

internal sealed class LogPanel : BufferedPanel
{
    private readonly RichTextBox _log;
    private readonly LinkLabel _copy;

    public LogPanel()
    {
        AccessibleName = "Live update output";

        _log = new RichTextBox
        {
            BackColor = UpdateTheme.BackgroundAlt,
            ForeColor = UpdateTheme.Text,
            Font = UpdateTheme.Mono,
            BorderStyle = BorderStyle.None,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            DetectUrls = false,
            TabStop = false,
        };
        _log.HandleCreated += (_, _) =>
        {
            try
            {
                UpdateNative.SetWindowTheme(
                    _log.Handle,
                    UpdateTheme.IsDark ? "DarkMode_Explorer" : "Explorer",
                    null);
            }
            catch { }
        };

        _copy = new LinkLabel
        {
            Text = "copy",
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleRight,
            Font = UpdateTheme.UiSmall,
            LinkColor = UpdateTheme.Muted,
            ActiveLinkColor = UpdateTheme.Accent,
            VisitedLinkColor = UpdateTheme.Muted,
            LinkBehavior = LinkBehavior.HoverUnderline,
            BackColor = UpdateTheme.Panel,
            TabStop = false,
            Cursor = Cursors.Hand,
        };
        _copy.LinkClicked += (_, _) => CopyAll();

        Controls.Add(_log);
        Controls.Add(_copy);
    }

    public void AppendLine(string timestamp, string tag, string message, Color tagColor, Color messageColor)
    {
        if (_log.IsDisposed) return;

        string safeMessage = message.Replace("\r", " ").Replace("\n", " ");
        try
        {
            _log.SelectionStart = _log.TextLength;
            _log.SelectionLength = 0;
            _log.SelectionColor = UpdateTheme.Dim;
            _log.AppendText($"{timestamp}  ");
            _log.SelectionColor = tagColor;
            _log.AppendText($"[{tag}]");
            _log.SelectionColor = messageColor;
            _log.AppendText($" {safeMessage}{Environment.NewLine}");
            _log.SelectionStart = _log.TextLength;
            _log.ScrollToCaret();
        }
        catch { }
    }

    public void AppendNotice(string message)
    {
        AppendLine(DateTime.Now.ToString("HH:mm:ss"), "info", message, UpdateTheme.Accent, UpdateTheme.Muted);
    }

    public void CopyAll()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_log.Text))
                Clipboard.SetText(_log.Text);
        }
        catch { }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutChildren();
    }

    private void LayoutChildren()
    {
        float s = Math.Max(1f, Height / 276f);
        int S(int value) => (int)Math.Round(value * s);

        _copy.Bounds = new Rectangle(Math.Max(0, Width - S(64)), S(9), S(52), S(22));
        _log.Bounds = new Rectangle(S(12), S(42), Math.Max(0, Width - S(24)), Math.Max(0, Height - S(54)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = Math.Max(1f, Height / 276f);
        int S(int value) => (int)Math.Round(value * s);

        RectangleF panelRect = new(0.5f * s, 0.5f * s, Width - 1.5f * s, Height - 1.5f * s);
        UpdateDrawing.FillRounded(g, UpdateTheme.Panel, panelRect, 8 * s);
        UpdateDrawing.DrawRounded(g, UpdateTheme.Border, Math.Max(1f, s), panelRect, 8 * s);

        int dotX = S(16);
        int dotY = S(19);
        int dotR = S(3);
        using (SolidBrush dot = new(UpdateTheme.Success))
            g.FillEllipse(dot, dotX - dotR, dotY - dotR, dotR * 2, dotR * 2);

        Rectangle headerRect = new(S(25), 0, Width - S(80), S(38));
        TextRenderer.DrawText(g, "LIVE OUTPUT", UpdateTheme.Label, headerRect, UpdateTheme.Dim,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        using (Pen divider = new(UpdateTheme.Border))
            g.DrawLine(divider, S(12), S(38), Width - S(12), S(38));
    }
}

internal sealed class FooterPanel : BufferedPanel
{
    private readonly FlatButton _viewLog;
    private readonly FlatButton _close;
    private float _progress;
    private Color _progressColor = UpdateTheme.Accent;
    private string _leftText = "00:00 elapsed";
    private string _statusText = "";
    private Color _statusColor = UpdateTheme.Muted;

    public event Action? ViewLogClicked;
    public event Action? CloseClicked;

    public float Progress => _progress;

    public FooterPanel()
    {
        AccessibleName = "Update actions";

        _viewLog = new FlatButton { Text = "View Log", TabStop = true };
        _viewLog.Click += (_, _) => ViewLogClicked?.Invoke();

        _close = new FlatButton { Text = "Close", Primary = true, Enabled = false, TabStop = true };
        _close.Click += (_, _) => CloseClicked?.Invoke();

        Controls.Add(_viewLog);
        Controls.Add(_close);
    }

    public void SetProgress(float value, Color color)
    {
        _progress = Math.Clamp(value, 0f, 100f);
        _progressColor = color;
        Invalidate();
    }

    public void SetLeftText(string text)
    {
        _leftText = text;
        Invalidate();
    }

    public void SetStatus(string text, Color color)
    {
        _statusText = text;
        _statusColor = color;
        Invalidate();
    }

    public void SetCloseEnabled(bool enabled)
    {
        _close.Enabled = enabled;
        _close.Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutButtons();
    }

    private void LayoutButtons()
    {
        float s = Math.Max(1f, Height / 62f);
        int S(int value) => (int)Math.Round(value * s);

        int height = S(30);
        int y = Height - S(35);
        int closeW = S(92);
        int viewW = S(104);
        int gap = S(8);
        int right = Width - S(20);

        _close.Bounds = new Rectangle(right - closeW, y, closeW, height);
        _viewLog.Bounds = new Rectangle(_close.Left - gap - viewW, y, viewW, height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = Math.Max(1f, Height / 62f);
        int S(int value) => (int)Math.Round(value * s);

        using (SolidBrush bg = new(UpdateTheme.Background))
            g.FillRectangle(bg, ClientRectangle);

        using (Pen divider = new(UpdateTheme.Border))
            g.DrawLine(divider, 0, 0, Width, 0);

        int left = S(20);
        int right = Width - S(20);
        string percentText = $"{(int)Math.Round(_progress)}%";
        int percentW = S(46);
        int barW = Math.Max(0, right - left - percentW - S(8));
        int barH = S(8);
        int barY = S(10);
        RectangleF barRect = new(left, barY, barW, barH);
        UpdateDrawing.FillRounded(g, UpdateTheme.Border, barRect, barH / 2f);

        if (_progress > 0.1f)
        {
            float fillW = Math.Max(barH, barW * (_progress / 100f));
            RectangleF fillRect = new(left, barY, Math.Min(barW, fillW), barH);
            UpdateDrawing.FillRounded(g, _progressColor, fillRect, barH / 2f);
        }

        Rectangle percentRect = new(left + barW + S(8), S(6), percentW, S(18));
        TextRenderer.DrawText(g, percentText, UpdateTheme.MonoSmall, percentRect, UpdateTheme.Muted,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        Rectangle leftRect = new(left, S(24), S(88), S(28));
        TextRenderer.DrawText(g, _leftText, UpdateTheme.MonoSmall, leftRect, UpdateTheme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        int statusX = left + S(92);
        int statusWidth = Math.Max(0, _viewLog.Left - statusX - S(8));
        if (statusWidth > S(20) && !string.IsNullOrWhiteSpace(_statusText))
        {
            Rectangle statusRect = new(statusX, S(23), statusWidth, S(30));
            TextRenderer.DrawText(g, _statusText, UpdateTheme.UiSmall, statusRect, _statusColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }
}

internal sealed class FlatButton : Control
{
    private bool _hover;
    private bool _pressed;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Primary { get; set; }

    public FlatButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        Font = UpdateTheme.Ui;
        AccessibleRole = AccessibleRole.PushButton;
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        AccessibleName = Text;
        Invalidate();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        _pressed = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && Enabled)
        {
            _pressed = true;
            Focus();
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;

        bool wasPressed = _pressed;
        _pressed = false;
        Invalidate();

        if (wasPressed && Enabled && ClientRectangle.Contains(e.Location))
            OnClick(EventArgs.Empty);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Enter or Keys.Space)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = Math.Max(1f, Height / 30f);
        int S(int value) => (int)Math.Round(value * s);
        RectangleF rect = new(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        float radius = S(6);

        if (!Enabled)
        {
            UpdateDrawing.FillRounded(g, UpdateTheme.Panel, rect, radius);
            UpdateDrawing.DrawRounded(g, UpdateTheme.Border, 1f, rect, radius);
            DrawText(g, UpdateTheme.Dim);
        }
        else if (Primary)
        {
            Color fill = _pressed
                ? UpdateTheme.AccentPressed
                : _hover ? UpdateTheme.AccentHover : UpdateTheme.Accent;
            UpdateDrawing.FillRounded(g, fill, rect, radius);
            UpdateDrawing.DrawRounded(g, fill, 1f, rect, radius);
            DrawText(g, UpdateTheme.OnAccent);
        }
        else
        {
            Color fill = _pressed
                ? UpdateTheme.Pressed
                : _hover ? UpdateTheme.PanelHover : UpdateTheme.Panel;
            UpdateDrawing.FillRounded(g, fill, rect, radius);
            UpdateDrawing.DrawRounded(g, UpdateTheme.Border, 1f, rect, radius);
            DrawText(g, _hover ? UpdateTheme.Text : UpdateTheme.Muted);
        }

        if (Focused && Enabled)
        {
            using Pen focus = new(UpdateTheme.Accent, 1f) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(focus, 3f, 3f, Width - 7f, Height - 7f);
        }
    }

    private void DrawText(Graphics g, Color color)
    {
        Rectangle rect = new(0, 0, Width, Height);
        TextRenderer.DrawText(g, Text, Font, rect, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}
