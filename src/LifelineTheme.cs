using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Skua.Shared.Avalonia.Services;

namespace Lifeline;

/// <summary>
/// Wires a plugin window into VibeSkua's theme system so it matches the host:
/// <list type="bullet">
///   <item>The window's <c>RequestedThemeVariant</c> is aligned with the active theme (so every
///         <c>DynamicResource</c> in the XAML resolves against the correct variant dictionary).</item>
///   <item>The native DWM window frame (resize border / dark-mode flag) is applied once the HWND
///         exists. This is the same call VibeSkua's own <c>DialogService</c> makes for its dialogs.</item>
/// </list>
/// The <c>DynamicResource</c> bindings in the XAML already track the Skua brushes in
/// <c>Application.Resources</c>; <c>ThemeResourceApplicator.ApplyAccentBrushes</c> mutates those
/// brushes in place, so the window body re-colors automatically whenever the active theme changes.
/// </summary>
internal static class LifelineTheme
{
    public static void Apply(Window window)
    {
        try
        {
            // Passing no isDarkTheme lets ThemeResourceApplicator infer it from
            // window.ActualThemeVariant / Application.RequestedThemeVariant - no IThemeService
            // lookup needed (the plugin has no reference to CommunityToolkit.Mvvm.DependencyInjection).
            ThemeResourceApplicator.ApplyTitleBarTheme(window);
        }
        catch
        {
            // A theme failure must never stop a diagnostic/log window from opening.
        }
    }

    /// <summary>
    /// Reads the live Skua brushes from the window and packages them for the WinForms
    /// update helper. Resolving through the window (rather than rebuilding colors from
    /// the theme CSV) keeps every accent/tint exactly as the user currently sees it.
    /// </summary>
    public static RestartTheme? CapturePalette(Window window)
    {
        try
        {
            string? Read(string key)
            {
                try
                {
                    if (window.TryFindResource(key, out object? value) && value is ISolidColorBrush brush)
                    {
                        Color c = brush.Color;
                        return $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
                    }
                }
                catch { }
                return null;
            }

            var theme = new RestartTheme
            {
                IsDark = window.ActualThemeVariant == ThemeVariant.Dark,
                Background = Read("SkuaPageBrush") ?? "",
                BackgroundAlt = Read("SkuaSurfaceAltBrush") ?? "",
                Surface = Read("SkuaSurfaceBrush") ?? "",
                SurfaceAlt = Read("SkuaSurfaceAltBrush") ?? "",
                PanelHover = Read("SkuaNavHoverBrush") ?? "",
                Border = Read("SkuaBorderBrush") ?? "",
                Text = Read("SkuaTextBrush") ?? "",
                Muted = Read("SkuaMutedTextBrush") ?? "",
                Accent = Read("SkuaAccentBrush") ?? "",
                AccentHover = Read("SkuaAccentHoverBrush") ?? "",
                AccentPressed = Read("SkuaAccentPressedBrush") ?? "",
                AccentForeground = Read("SkuaAccentForegroundBrush") ?? "",
                Success = Read("SkuaSuccessBrush") ?? "",
                Warning = Read("SkuaWarningBrush") ?? "",
                Danger = Read("SkuaDangerBrush") ?? "",
            };

            // An empty payload is worse than no payload: the helper has a better
            // fallback (Skua.settings.json + the base Skua palette).
            return string.IsNullOrEmpty(theme.Background) && string.IsNullOrEmpty(theme.Accent)
                ? null
                : theme;
        }
        catch
        {
            return null;
        }
    }
}
