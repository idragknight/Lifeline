using System.Drawing;
using System.Globalization;
using System.Text.Json;

namespace LifelineHelper;

/// <summary>
/// Active colors used by every custom-painted control in the update window.
/// <see cref="Apply"/> must run before any control is constructed.
/// </summary>
internal static class UpdateTheme
{
    public static Color Background { get; private set; } = Color.FromArgb(11, 15, 20);
    public static Color BackgroundAlt { get; private set; } = Color.FromArgb(14, 19, 26);
    public static Color Panel { get; private set; } = Color.FromArgb(18, 24, 33);
    public static Color PanelHover { get; private set; } = Color.FromArgb(25, 33, 45);
    public static Color Pressed { get; private set; } = Color.FromArgb(31, 42, 57);
    public static Color Border { get; private set; } = Color.FromArgb(37, 48, 61);
    public static Color Text { get; private set; } = Color.FromArgb(230, 237, 243);
    public static Color Muted { get; private set; } = Color.FromArgb(139, 152, 169);
    public static Color Dim { get; private set; } = Color.FromArgb(93, 107, 124);
    public static Color Accent { get; private set; } = Color.FromArgb(96, 165, 250);
    public static Color AccentHover { get; private set; } = Color.FromArgb(130, 180, 255);
    public static Color AccentPressed { get; private set; } = Color.FromArgb(75, 130, 220);
    public static Color OnAccent { get; private set; } = Color.FromArgb(11, 15, 20);
    public static Color Success { get; private set; } = Color.FromArgb(74, 222, 128);
    public static Color Warn { get; private set; } = Color.FromArgb(245, 158, 11);
    public static Color Error { get; private set; } = Color.FromArgb(248, 113, 113);
    public static bool IsDark { get; private set; } = true;

    /// <summary>
    /// Applies the palette before any control is constructed. All custom painting
    /// reads these properties, so one call is enough for the whole window.
    /// </summary>
    public static void Apply(UpdatePalette palette)
    {
        Background = palette.Background;
        BackgroundAlt = palette.BackgroundAlt;
        Panel = palette.Panel;
        PanelHover = palette.PanelHover;
        Pressed = palette.Pressed;
        Border = palette.Border;
        Text = palette.Text;
        Muted = palette.Muted;
        Dim = palette.Dim;
        Accent = palette.Accent;
        AccentHover = palette.AccentHover;
        AccentPressed = palette.AccentPressed;
        OnAccent = palette.OnAccent;
        Success = palette.Success;
        Warn = palette.Warn;
        Error = palette.Error;
        IsDark = palette.IsDark;
    }

    public static readonly Font Ui = new("Segoe UI", 9f);
    public static readonly Font UiSmall = new("Segoe UI", 8.25f);
    public static readonly Font UiBold = new("Segoe UI", 9.25f, FontStyle.Bold);
    public static readonly Font Header = new("Segoe UI", 11f, FontStyle.Bold);
    public static readonly Font Mono = new("Consolas", 8.75f);
    public static readonly Font MonoSmall = new("Consolas", 8.25f);
    public static readonly Font Label = new("Segoe UI", 7.75f, FontStyle.Bold);
}

/// <summary>
/// Runtime palette for the update window. Resolution order:
///   1. <c>RestartRequest.Theme</c> — captured from the live Skua window by the plugin.
///   2. <c>%APPDATA%\VibeSkua\Skua.settings.json</c> → <c>shared.CurrentTheme</c>.
///   3. Built-in dark palette (the 1.2.1 look) when neither source is available.
/// Keeping this next to <see cref="UpdateTheme"/> means every custom-painted control
/// follows the host theme from one helper-side theme file.
/// </summary>
internal sealed class UpdatePalette
{
    public Color Background { get; init; }
    public Color BackgroundAlt { get; init; }
    public Color Panel { get; init; }
    public Color PanelHover { get; init; }
    public Color Pressed { get; init; }
    public Color Border { get; init; }
    public Color Text { get; init; }
    public Color Muted { get; init; }
    public Color Dim { get; init; }
    public Color Accent { get; init; }
    public Color AccentHover { get; init; }
    public Color AccentPressed { get; init; }
    public Color OnAccent { get; init; }
    public Color Success { get; init; }
    public Color Warn { get; init; }
    public Color Error { get; init; }
    public bool IsDark { get; init; }

    public static UpdatePalette Resolve(string? requestPath)
    {
        RestartTheme? requestTheme = ReadRequestTheme(requestPath);
        if (requestTheme is not null)
            return FromTheme(requestTheme);

        return FromSkuaSettings() ?? Default;
    }

    /// <summary>The pre-1.2.2 dark palette, kept as a safe last resort.</summary>
    public static UpdatePalette Default { get; } = new()
    {
        IsDark = true,
        Background = Color.FromArgb(11, 15, 20),
        BackgroundAlt = Color.FromArgb(14, 19, 26),
        Panel = Color.FromArgb(18, 24, 33),
        PanelHover = Color.FromArgb(25, 33, 45),
        Pressed = Color.FromArgb(31, 42, 57),
        Border = Color.FromArgb(37, 48, 61),
        Text = Color.FromArgb(230, 237, 243),
        Muted = Color.FromArgb(139, 152, 169),
        Dim = Color.FromArgb(93, 107, 124),
        Accent = Color.FromArgb(96, 165, 250),
        AccentHover = Color.FromArgb(130, 180, 255),
        AccentPressed = Color.FromArgb(75, 130, 220),
        OnAccent = Color.FromArgb(11, 15, 20),
        Success = Color.FromArgb(74, 222, 128),
        Warn = Color.FromArgb(245, 158, 11),
        Error = Color.FromArgb(248, 113, 113),
    };

    private static UpdatePalette FromTheme(RestartTheme theme)
    {
        UpdatePalette basis = Basis(theme.IsDark);

        Color accent = Parse(theme.Accent, basis.Accent);
        Color onAccent = Parse(theme.AccentForeground, ContrastText(accent));

        return new UpdatePalette
        {
            IsDark = theme.IsDark,
            Background = Parse(theme.Background, basis.Background),
            BackgroundAlt = Parse(theme.BackgroundAlt, basis.BackgroundAlt),
            Panel = Parse(theme.Surface, basis.Panel),
            PanelHover = Parse(theme.PanelHover, basis.PanelHover),
            Pressed = Blend(Parse(theme.PanelHover, basis.PanelHover), Parse(theme.Text, basis.Text), 0.10),
            Border = Parse(theme.Border, basis.Border),
            Text = Parse(theme.Text, basis.Text),
            Muted = Parse(theme.Muted, basis.Muted),
            Dim = Blend(Parse(theme.Background, basis.Background), Parse(theme.Muted, basis.Muted), 0.55),
            Accent = accent,
            AccentHover = Parse(theme.AccentHover, Lighten(accent, 0.10)),
            AccentPressed = Parse(theme.AccentPressed, Darken(accent, 0.12)),
            OnAccent = onAccent,
            Success = Parse(theme.Success, basis.Success),
            Warn = Parse(theme.Warning, basis.Warn),
            Error = Parse(theme.Danger, basis.Error),
        };
    }

    private static RestartTheme? ReadRequestTheme(string? requestPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(requestPath) || !File.Exists(requestPath))
                return null;

            RestartRequest? request = JsonSerializer.Deserialize<RestartRequest>(File.ReadAllText(requestPath));
            return request?.Theme;
        }
        catch
        {
            return null;
        }
    }

    private static UpdatePalette? FromSkuaSettings()
    {
        try
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "VibeSkua", "Skua.settings.json");
            if (!File.Exists(path)) return null;

            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("shared", out JsonElement shared)
                || !shared.TryGetProperty("CurrentTheme", out JsonElement themeElement)
                || themeElement.ValueKind != JsonValueKind.String)
                return null;

            string csv = themeElement.GetString() ?? "";
            string[] parts = csv.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length < 3) return null;

            bool dark = parts.Length > 1
                ? parts[1].Equals("Dark", StringComparison.OrdinalIgnoreCase)
                : true;
            UpdatePalette basis = Basis(dark);
            Color accent = Parse(parts[2], basis.Accent);
            Color onAccent = parts.Length > 4
                ? Parse(parts[4], ContrastText(accent))
                : ContrastText(accent);

            return new UpdatePalette
            {
                IsDark = dark,
                Background = basis.Background,
                BackgroundAlt = basis.BackgroundAlt,
                Panel = basis.Panel,
                PanelHover = basis.PanelHover,
                Pressed = basis.Pressed,
                Border = basis.Border,
                Text = basis.Text,
                Muted = basis.Muted,
                Dim = basis.Dim,
                Accent = accent,
                AccentHover = Lighten(accent, 0.10),
                AccentPressed = Darken(accent, 0.12),
                OnAccent = onAccent,
                Success = basis.Success,
                Warn = basis.Warn,
                Error = basis.Error,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Skua's built-in base brushes for the requested light/dark variant.</summary>
    private static UpdatePalette Basis(bool dark) => dark
        ? new UpdatePalette
        {
            IsDark = true,
            Background = Hex(0x0A0A0A),
            BackgroundAlt = Hex(0x181818),
            Panel = Hex(0x121212),
            PanelHover = Hex(0x222222),
            Pressed = Hex(0x2E2E2E),
            Border = Hex(0x282828),
            Text = Hex(0xF5F5F5),
            Muted = Hex(0xA3A3A3),
            Dim = Blend(Hex(0x0A0A0A), Hex(0xA3A3A3), 0.55),
            Accent = Color.FromArgb(96, 165, 250),
            AccentHover = Color.FromArgb(130, 180, 255),
            AccentPressed = Color.FromArgb(75, 130, 220),
            OnAccent = Color.FromArgb(11, 15, 20),
            Success = Hex(0x34D399),
            Warn = Hex(0xFBBF24),
            Error = Hex(0xEF4444),
        }
        : new UpdatePalette
        {
            IsDark = false,
            Background = Hex(0xFAFAFA),
            BackgroundAlt = Hex(0xF5F5F5),
            Panel = Hex(0xFFFFFF),
            PanelHover = Hex(0xECEFF1),
            Pressed = Hex(0xD8DCDE),
            Border = Hex(0xE0E0E0),
            Text = Hex(0x212121),
            Muted = Hex(0x616161),
            Dim = Blend(Hex(0xFAFAFA), Hex(0x616161), 0.55),
            Accent = Color.FromArgb(96, 165, 250),
            AccentHover = Color.FromArgb(130, 180, 255),
            AccentPressed = Color.FromArgb(75, 130, 220),
            OnAccent = Color.FromArgb(11, 15, 20),
            Success = Hex(0x059669),
            Warn = Hex(0xB45309),
            Error = Hex(0xDC2626),
        };

    private static Color Hex(uint rgb) =>
        Color.FromArgb(255, (int)(rgb >> 16) & 0xFF, (int)(rgb >> 8) & 0xFF, (int)rgb & 0xFF);

    public static Color Parse(string? value, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;

        string text = value.Trim().TrimStart('#');
        if (text.Length == 6) text = "FF" + text;
        if (text.Length != 8
            || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
            return fallback;

        return Color.FromArgb((int)argb);
    }

    private static Color Blend(Color from, Color to, double amount)
    {
        amount = Math.Clamp(amount, 0d, 1d);
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromArgb(Mix(from.A, to.A), Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }

    private static Color Lighten(Color color, double amount) => Color.FromArgb(
        color.A,
        Lighten(color.R, amount), Lighten(color.G, amount), Lighten(color.B, amount));

    private static byte Lighten(byte channel, double amount) =>
        (byte)Math.Clamp(channel + (255 - channel) * amount, 0, 255);

    private static Color Darken(Color color, double amount) => Color.FromArgb(
        color.A,
        (byte)Math.Clamp(color.R * (1 - amount), 0, 255),
        (byte)Math.Clamp(color.G * (1 - amount), 0, 255),
        (byte)Math.Clamp(color.B * (1 - amount), 0, 255));

    private static Color ContrastText(Color background)
    {
        double white = ContrastRatio(background, Color.White);
        double black = ContrastRatio(background, Color.FromArgb(17, 17, 17));
        return white >= black ? Color.White : Color.FromArgb(17, 17, 17);
    }

    private static double ContrastRatio(Color a, Color b)
    {
        double la = Luminance(a);
        double lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            double c = value / 255d;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }
}
