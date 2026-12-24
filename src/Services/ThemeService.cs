using System.Windows;
using System.Windows.Media;
using SimpleAutoBackup.Models;
using MediaColor = System.Windows.Media.Color;
using Registry = Microsoft.Win32.Registry;

namespace SimpleAutoBackup.Services;

public static class ThemeService
{
    public static bool IsDarkTheme(string theme) =>
        theme switch
        {
            AppSettings.DarkTheme => true,
            AppSettings.SystemTheme => IsSystemDarkTheme(),
            _ => false,
        };

    public static string GetLogoPngResource(string theme) =>
        IsDarkTheme(theme)
            ? "pack://application:,,,/assets/logo-dark.png"
            : "pack://application:,,,/assets/logo-light.png";

    public static string GetLogoIcoResource(string theme) =>
        IsDarkTheme(theme)
            ? "pack://application:,,,/assets/logo-dark.ico"
            : "pack://application:,,,/assets/logo-light.ico";

    public static void Apply(System.Windows.Application application, string theme)
    {
        ApplyPalette(application.Resources, CreatePalette(theme));
    }

    public static void Apply(Window window, string theme)
    {
        Apply(window, theme, 30);
    }

    public static void Apply(
        Window window,
        string theme,
        int transparentOpacityPercent) =>
        ApplyPalette(
            window.Resources,
            CreatePalette(theme, transparentOpacityPercent));

    private static void ApplyPalette(
        ResourceDictionary resources,
        IReadOnlyDictionary<string, MediaColor> palette)
    {
        foreach (var (key, color) in palette)
        {
            resources[key] = new SolidColorBrush(color);
        }
    }

    private static Dictionary<string, MediaColor> CreatePalette(
        string theme,
        int transparentOpacityPercent = 30)
    {
        if (theme is AppSettings.TransparentTheme
            or AppSettings.TransparentDarkTheme
            or AppSettings.TransparentLightTheme)
        {
            var useLightGlass = theme == AppSettings.TransparentLightTheme;
            var opacity = (byte)Math.Round(
                Math.Clamp(transparentOpacityPercent, 10, 100) * 255 / 100d);
            var foreground = useLightGlass
                ? MediaColor.FromRgb(0x12, 0x12, 0x12)
                : MediaColor.FromRgb(0xFF, 0xFF, 0xFF);
            var muted = useLightGlass
                ? MediaColor.FromRgb(0x45, 0x45, 0x45)
                : MediaColor.FromRgb(0xE0, 0xE0, 0xE0);
            var tint = useLightGlass
                ? MediaColor.FromRgb(0xFF, 0xFF, 0xFF)
                : MediaColor.FromRgb(0x10, 0x10, 0x10);
            var border = useLightGlass
                ? MediaColor.FromRgb(0x22, 0x22, 0x22)
                : MediaColor.FromRgb(0xF5, 0xF5, 0xF5);
            return new Dictionary<string, MediaColor>
            {
                ["BackgroundBrush"] = MediaColor.FromArgb(opacity, tint.R, tint.G, tint.B),
                ["PanelBrush"] = MediaColor.FromArgb(opacity, tint.R, tint.G, tint.B),
                ["SurfaceBrush"] = MediaColor.FromArgb(opacity, tint.R, tint.G, tint.B),
                ["BorderBrush"] = MediaColor.FromArgb(0x99, border.R, border.G, border.B),
                ["RowDividerBrush"] = MediaColor.FromArgb(0x66, border.R, border.G, border.B),
                ["TextBrush"] = foreground,
                ["MutedBrush"] = muted,
                ["PrimaryBrush"] = foreground,
                ["HeaderBrush"] = MediaColor.FromArgb(opacity, tint.R, tint.G, tint.B),
                ["DangerBrush"] = useLightGlass
                    ? MediaColor.FromRgb(0xB3, 0x26, 0x1E)
                    : MediaColor.FromRgb(0xFF, 0x7B, 0x72),
                ["HoverBrush"] = MediaColor.FromArgb(0x44, border.R, border.G, border.B),
                ["SelectedBrush"] = MediaColor.FromArgb(0x99, border.R, border.G, border.B),
                ["OnPrimaryBrush"] = useLightGlass ? Colors.White : MediaColor.FromRgb(0x11, 0x11, 0x11),
                ["ColumnHeaderBrush"] = MediaColor.FromArgb(opacity, tint.R, tint.G, tint.B),
                ["RowHeaderBrush"] = MediaColor.FromArgb(opacity, tint.R, tint.G, tint.B),
                ["ProgressTrackBrush"] = MediaColor.FromArgb(0x99, border.R, border.G, border.B),
                ["DialogBadgeBrush"] = MediaColor.FromArgb(opacity, tint.R, tint.G, tint.B),
            };
        }

        var isDark = IsDarkTheme(theme);
        var palette = isDark
            ? new Dictionary<string, MediaColor>
            {
                ["BackgroundBrush"] = MediaColor.FromRgb(0x12, 0x12, 0x12),
                ["PanelBrush"] = MediaColor.FromRgb(0x1E, 0x1E, 0x1E),
                ["SurfaceBrush"] = MediaColor.FromRgb(0x24, 0x24, 0x24),
                ["BorderBrush"] = MediaColor.FromRgb(0x55, 0x55, 0x55),
                ["RowDividerBrush"] = MediaColor.FromRgb(0x38, 0x38, 0x38),
                ["TextBrush"] = MediaColor.FromRgb(0xF5, 0xF5, 0xF5),
                ["MutedBrush"] = MediaColor.FromRgb(0xB3, 0xB3, 0xB3),
                ["PrimaryBrush"] = MediaColor.FromRgb(0xF2, 0xF2, 0xF2),
                ["HeaderBrush"] = MediaColor.FromRgb(0x10, 0x10, 0x10),
                ["DangerBrush"] = MediaColor.FromRgb(0xFF, 0x7B, 0x72),
                ["HoverBrush"] = MediaColor.FromRgb(0x33, 0x33, 0x33),
                ["SelectedBrush"] = MediaColor.FromRgb(0xE8, 0xE8, 0xE8),
                ["OnPrimaryBrush"] = MediaColor.FromRgb(0x11, 0x11, 0x11),
                ["ColumnHeaderBrush"] = MediaColor.FromRgb(0x2B, 0x2B, 0x2B),
                ["RowHeaderBrush"] = MediaColor.FromRgb(0x22, 0x22, 0x22),
                ["ProgressTrackBrush"] = MediaColor.FromRgb(0x3A, 0x3A, 0x3A),
                ["DialogBadgeBrush"] = MediaColor.FromRgb(0x30, 0x30, 0x30),
            }
            : new Dictionary<string, MediaColor>
            {
                ["BackgroundBrush"] = MediaColor.FromRgb(0xFF, 0xFF, 0xFF),
                ["PanelBrush"] = MediaColor.FromRgb(0xFF, 0xFF, 0xFF),
                ["SurfaceBrush"] = MediaColor.FromRgb(0xFF, 0xFF, 0xFF),
                ["BorderBrush"] = MediaColor.FromRgb(0x70, 0x70, 0x70),
                ["RowDividerBrush"] = MediaColor.FromRgb(0xD2, 0xD2, 0xD2),
                ["TextBrush"] = MediaColor.FromRgb(0x17, 0x17, 0x17),
                ["MutedBrush"] = MediaColor.FromRgb(0x66, 0x66, 0x66),
                ["PrimaryBrush"] = MediaColor.FromRgb(0x11, 0x11, 0x11),
                ["HeaderBrush"] = MediaColor.FromRgb(0x11, 0x11, 0x11),
                ["DangerBrush"] = MediaColor.FromRgb(0xB3, 0x26, 0x1E),
                ["HoverBrush"] = MediaColor.FromRgb(0xF0, 0xF0, 0xF0),
                ["SelectedBrush"] = MediaColor.FromRgb(0x11, 0x11, 0x11),
                ["OnPrimaryBrush"] = Colors.White,
                ["ColumnHeaderBrush"] = MediaColor.FromRgb(0xEE, 0xEE, 0xEE),
                ["RowHeaderBrush"] = MediaColor.FromRgb(0xF5, 0xF5, 0xF5),
                ["ProgressTrackBrush"] = MediaColor.FromRgb(0xE9, 0xE9, 0xE9),
                ["DialogBadgeBrush"] = MediaColor.FromRgb(0xF0, 0xF0, 0xF0),
            };
        return palette;
    }

    private static bool IsSystemDarkTheme()
    {
        using var personalizationKey = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return personalizationKey?.GetValue("AppsUseLightTheme") is int appTheme
            && appTheme == 0;
    }
}
