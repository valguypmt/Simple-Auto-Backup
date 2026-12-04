using System.Windows.Media;
using SimpleAutoBackup.Models;
using MediaColor = System.Windows.Media.Color;
using Registry = Microsoft.Win32.Registry;

namespace SimpleAutoBackup.Services;

public static class ThemeService
{
    public static void Apply(System.Windows.Application application, string theme)
    {
        var isDark = theme switch
        {
            AppSettings.DarkTheme => true,
            AppSettings.SystemTheme => IsSystemDarkTheme(),
            _ => false,
        };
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

        foreach (var (key, color) in palette)
        {
            application.Resources[key] = new SolidColorBrush(color);
        }
    }

    private static bool IsSystemDarkTheme()
    {
        using var personalizationKey = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return personalizationKey?.GetValue("AppsUseLightTheme") is int appTheme
            && appTheme == 0;
    }
}
