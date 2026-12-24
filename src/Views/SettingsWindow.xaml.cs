using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using SimpleAutoBackup.Models;
using SimpleAutoBackup.Services;
using MessageBox = SimpleAutoBackup.Views.AppDialog;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;

namespace SimpleAutoBackup.Views;

public partial class SettingsWindow : Window
{
    private readonly Func<AppSettings, bool> _applySettings;
    private readonly Func<System.Windows.Point> _getCurrentWidgetPosition;
    private readonly Func<System.Windows.Point> _resetWidgetPosition;
    private readonly Action<string, int> _previewWidgetAppearance;
    private readonly Action<string> _previewWidgetSize;

    public AppSettings Settings { get; private set; }

    public SettingsWindow(
        AppSettings currentSettings,
        Func<AppSettings, bool> applySettings,
        Func<System.Windows.Point> getCurrentWidgetPosition,
        Func<System.Windows.Point> resetWidgetPosition,
        Action<string, int> previewWidgetAppearance,
        Action<string> previewWidgetSize)
    {
        InitializeComponent();
        _applySettings = applySettings;
        _getCurrentWidgetPosition = getCurrentWidgetPosition;
        _resetWidgetPosition = resetWidgetPosition;
        _previewWidgetAppearance = previewWidgetAppearance;
        _previewWidgetSize = previewWidgetSize;
        var currentWidgetPosition = getCurrentWidgetPosition();
        Settings = new AppSettings
        {
            Theme = currentSettings.Theme,
            Language = currentSettings.Language,
            StartWithWindows = currentSettings.StartWithWindows,
            MinimizeOnLaunch = currentSettings.MinimizeOnLaunch,
            LogsVisible = currentSettings.LogsVisible,
            LogsWidth = currentSettings.LogsWidth,
            DefaultBackupSlots = currentSettings.DefaultBackupSlots,
            DefaultArchiveFormat = currentSettings.DefaultArchiveFormat,
            DefaultScheduleDays = currentSettings.DefaultScheduleDays,
            DefaultScheduleHours = currentSettings.DefaultScheduleHours,
            DefaultScheduleMinutes = currentSettings.DefaultScheduleMinutes,
            MinimizeToTray = currentSettings.MinimizeToTray,
            BackupWidgetEnabled = currentSettings.BackupWidgetEnabled,
            BackupWidgetTheme = currentSettings.BackupWidgetTheme,
            BackupWidgetSize = currentSettings.BackupWidgetSize,
            BackupWidgetOpacity = currentSettings.BackupWidgetOpacity,
            BackupWidgetAppSystemOpacity = currentSettings.BackupWidgetAppSystemOpacity,
            BackupWidgetClickThrough = currentSettings.BackupWidgetClickThrough,
            BackupWidgetAlwaysOnTop = currentSettings.BackupWidgetAlwaysOnTop,
            BackupWidgetPositionLocked = currentSettings.BackupWidgetPositionLocked,
            BackupWidgetUseSpecificStartPosition = currentSettings.BackupWidgetUseSpecificStartPosition,
            BackupWidgetLeft = currentSettings.BackupWidgetUseSpecificStartPosition
                ? currentSettings.BackupWidgetLeft ?? currentWidgetPosition.X
                : currentWidgetPosition.X,
            BackupWidgetTop = currentSettings.BackupWidgetUseSpecificStartPosition
                ? currentSettings.BackupWidgetTop ?? currentWidgetPosition.Y
                : currentWidgetPosition.Y,
            ConfirmBeforeDelete = currentSettings.ConfirmBeforeDelete,
            ConfirmBeforeClearLogs = currentSettings.ConfirmBeforeClearLogs,
            ConfirmBeforePauseResume = currentSettings.ConfirmBeforePauseResume,
        };

        SystemThemeRadioButton.IsChecked = Settings.Theme == AppSettings.SystemTheme;
        DarkThemeRadioButton.IsChecked = Settings.Theme == AppSettings.DarkTheme;
        LightThemeRadioButton.IsChecked = Settings.Theme == AppSettings.LightTheme;
        EnglishLanguageRadioButton.IsChecked = Settings.Language == "en";
        VietnameseLanguageRadioButton.IsChecked = Settings.Language == "vi";
        SpanishLanguageRadioButton.IsChecked = Settings.Language == "es";
        ChineseLanguageRadioButton.IsChecked = Settings.Language == "zh";
        StartWithWindowsCheckBox.IsChecked = Settings.StartWithWindows;
        MinimizeOnLaunchCheckBox.IsChecked = Settings.MinimizeOnLaunch;
        LogsVisibleCheckBox.IsChecked = Settings.LogsVisible;
        MinimizeToTrayCheckBox.IsChecked = Settings.MinimizeToTray;
        BackupWidgetEnabledCheckBox.IsChecked = Settings.BackupWidgetEnabled;
        BackupWidgetAppThemeRadioButton.IsChecked =
            Settings.BackupWidgetTheme == AppSettings.AppTheme;
        BackupWidgetSystemThemeRadioButton.IsChecked =
            Settings.BackupWidgetTheme == AppSettings.SystemTheme;
        BackupWidgetTransparentDarkThemeRadioButton.IsChecked =
            Settings.BackupWidgetTheme == AppSettings.TransparentDarkTheme;
        BackupWidgetTransparentLightThemeRadioButton.IsChecked =
            Settings.BackupWidgetTheme == AppSettings.TransparentLightTheme;
        BackupWidgetSmallSizeRadioButton.IsChecked =
            Settings.BackupWidgetSize == AppSettings.SmallWidgetSize;
        BackupWidgetMediumSizeRadioButton.IsChecked =
            Settings.BackupWidgetSize == AppSettings.MediumWidgetSize;
        BackupWidgetLargeSizeRadioButton.IsChecked =
            Settings.BackupWidgetSize == AppSettings.LargeWidgetSize;
        BackupWidgetExtremeSizeRadioButton.IsChecked =
            Settings.BackupWidgetSize == AppSettings.ExtremeWidgetSize;
        BackupWidgetOpacitySlider.Value = IsAppOrSystemWidgetThemeSelected()
            ? Settings.BackupWidgetAppSystemOpacity
            : Settings.BackupWidgetOpacity;
        BackupWidgetClickThroughCheckBox.IsChecked = Settings.BackupWidgetClickThrough;
        BackupWidgetAlwaysOnTopCheckBox.IsChecked = Settings.BackupWidgetAlwaysOnTop;
        BackupWidgetPositionLockedCheckBox.IsChecked = Settings.BackupWidgetPositionLocked;
        BackupWidgetRememberPositionRadioButton.IsChecked =
            !Settings.BackupWidgetUseSpecificStartPosition;
        BackupWidgetSpecificPositionRadioButton.IsChecked =
            Settings.BackupWidgetUseSpecificStartPosition;
        BackupWidgetLeftTextBox.Text = FormatPosition(Settings.BackupWidgetLeft!.Value);
        BackupWidgetTopTextBox.Text = FormatPosition(Settings.BackupWidgetTop!.Value);
        ConfirmBeforeDeleteCheckBox.IsChecked = Settings.ConfirmBeforeDelete;
        ConfirmBeforeClearLogsCheckBox.IsChecked = Settings.ConfirmBeforeClearLogs;
        ConfirmBeforePauseResumeCheckBox.IsChecked = Settings.ConfirmBeforePauseResume;
        SyncWindowIcon(Settings.Theme);
        SystemThemeRadioButton.Checked += AppThemeSelection_Changed;
        DarkThemeRadioButton.Checked += AppThemeSelection_Changed;
        LightThemeRadioButton.Checked += AppThemeSelection_Changed;
        DefaultBackupSlotsTextBox.Text =
            Settings.DefaultBackupSlots.ToString(CultureInfo.InvariantCulture);
        DefaultSevenZipArchiveFormatRadioButton.IsChecked =
            Settings.DefaultArchiveFormat == BackupJob.SevenZipArchiveFormat;
        DefaultZipArchiveFormatRadioButton.IsChecked =
            Settings.DefaultArchiveFormat != BackupJob.SevenZipArchiveFormat;
        DefaultScheduleDaysTextBox.Text =
            Settings.DefaultScheduleDays.ToString(CultureInfo.InvariantCulture);
        DefaultScheduleHoursTextBox.Text =
            Settings.DefaultScheduleHours.ToString(CultureInfo.InvariantCulture);
        DefaultScheduleMinutesTextBox.Text =
            Settings.DefaultScheduleMinutes.ToString(CultureInfo.InvariantCulture);

        BackupWidgetAppThemeRadioButton.Checked += WidgetAppearance_Changed;
        BackupWidgetSystemThemeRadioButton.Checked += WidgetAppearance_Changed;
        BackupWidgetTransparentDarkThemeRadioButton.Checked += WidgetAppearance_Changed;
        BackupWidgetTransparentLightThemeRadioButton.Checked += WidgetAppearance_Changed;
        BackupWidgetSmallSizeRadioButton.Checked += WidgetSize_Changed;
        BackupWidgetMediumSizeRadioButton.Checked += WidgetSize_Changed;
        BackupWidgetLargeSizeRadioButton.Checked += WidgetSize_Changed;
        BackupWidgetExtremeSizeRadioButton.Checked += WidgetSize_Changed;
        BackupWidgetOpacitySlider.ValueChanged += WidgetOpacitySlider_ValueChanged;
    }

    private void AppThemeSelection_Changed(object sender, RoutedEventArgs e)
    {
        var theme = SystemThemeRadioButton.IsChecked == true
            ? AppSettings.SystemTheme
            : DarkThemeRadioButton.IsChecked == true
                ? AppSettings.DarkTheme
                : AppSettings.LightTheme;
        SyncWindowIcon(theme);
    }

    private void SyncWindowIcon(string theme)
    {
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
            new Uri(ThemeService.GetLogoIcoResource(theme), UriKind.Absolute));
    }

    private void ApplySettingsButton_Click(object sender, RoutedEventArgs e)
    {
        ApplySettings(closeAfterApply: false);
    }

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        ApplySettings(closeAfterApply: true);
    }

    private void ApplySettings(bool closeAfterApply)
    {
        var useSpecificStartPosition = BackupWidgetSpecificPositionRadioButton.IsChecked == true;
        var backupWidgetLeft = Settings.BackupWidgetLeft;
        var backupWidgetTop = Settings.BackupWidgetTop;
        if (useSpecificStartPosition)
        {
            if (!double.TryParse(
                    BackupWidgetLeftTextBox.Text,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var left)
                || !double.IsFinite(left)
                || left < int.MinValue
                || left > int.MaxValue
                || !double.TryParse(
                    BackupWidgetTopTextBox.Text,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var top)
                || !double.IsFinite(top)
                || top < int.MinValue
                || top > int.MaxValue)
            {
                MessageBox.Show(
                    this,
                    LocalizationService.Instance["SettingsInvalidWidgetPosition"],
                    LocalizationService.Instance["InvalidWidgetPosition"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            backupWidgetLeft = left;
            backupWidgetTop = top;
        }

        if (!int.TryParse(
                DefaultBackupSlotsTextBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var defaultBackupSlots)
            || defaultBackupSlots < BackupJob.MinimumBackupSlots
            || defaultBackupSlots > BackupJob.MaximumBackupSlots)
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance.Format(
                    "SettingsInvalidSlots",
                    BackupJob.MinimumBackupSlots,
                    BackupJob.MaximumBackupSlots),
                LocalizationService.Instance["InvalidDefaultSlots"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(
                DefaultScheduleDaysTextBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var defaultScheduleDays)
            || defaultScheduleDays > BackupSchedule.MaximumDays
            || !int.TryParse(
                DefaultScheduleHoursTextBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var defaultScheduleHours)
            || defaultScheduleHours > 23
            || !int.TryParse(
                DefaultScheduleMinutesTextBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var defaultScheduleMinutes)
            || defaultScheduleMinutes > 59)
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance.Format(
                    "SettingsInvalidSchedule",
                    BackupSchedule.MaximumDays),
                LocalizationService.Instance["InvalidDefaultSchedule"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var updatedSettings = new AppSettings
        {
            Theme = SystemThemeRadioButton.IsChecked == true
                ? AppSettings.SystemTheme
                : DarkThemeRadioButton.IsChecked == true
                    ? AppSettings.DarkTheme
                    : AppSettings.LightTheme,
            Language = EnglishLanguageRadioButton.IsChecked == true
                ? "en"
                : VietnameseLanguageRadioButton.IsChecked == true
                    ? "vi"
                    : SpanishLanguageRadioButton.IsChecked == true
                        ? "es"
                        : "zh",
            StartWithWindows = StartWithWindowsCheckBox.IsChecked == true,
            MinimizeOnLaunch = MinimizeOnLaunchCheckBox.IsChecked == true,
            LogsVisible = LogsVisibleCheckBox.IsChecked == true,
            LogsWidth = Settings.LogsWidth,
            DefaultBackupSlots = defaultBackupSlots,
            DefaultArchiveFormat = DefaultSevenZipArchiveFormatRadioButton.IsChecked == true
                ? BackupJob.SevenZipArchiveFormat
                : BackupJob.ZipArchiveFormat,
            DefaultScheduleDays = defaultScheduleDays,
            DefaultScheduleHours = defaultScheduleHours,
            DefaultScheduleMinutes = defaultScheduleMinutes,
            MinimizeToTray = MinimizeToTrayCheckBox.IsChecked == true,
            BackupWidgetEnabled = BackupWidgetEnabledCheckBox.IsChecked == true,
            BackupWidgetTheme = BackupWidgetAppThemeRadioButton.IsChecked == true
                ? AppSettings.AppTheme
                : BackupWidgetSystemThemeRadioButton.IsChecked == true
                    ? AppSettings.SystemTheme
                    : BackupWidgetTransparentDarkThemeRadioButton.IsChecked == true
                        ? AppSettings.TransparentDarkTheme
                        : AppSettings.TransparentLightTheme,
            BackupWidgetSize = BackupWidgetMediumSizeRadioButton.IsChecked == true
                ? AppSettings.MediumWidgetSize
                : BackupWidgetLargeSizeRadioButton.IsChecked == true
                    ? AppSettings.LargeWidgetSize
                    : BackupWidgetExtremeSizeRadioButton.IsChecked == true
                        ? AppSettings.ExtremeWidgetSize
                        : AppSettings.SmallWidgetSize,
            BackupWidgetOpacity = Settings.BackupWidgetOpacity,
            BackupWidgetAppSystemOpacity = Settings.BackupWidgetAppSystemOpacity,
            BackupWidgetClickThrough = BackupWidgetClickThroughCheckBox.IsChecked == true,
            BackupWidgetAlwaysOnTop = BackupWidgetAlwaysOnTopCheckBox.IsChecked == true,
            BackupWidgetPositionLocked = BackupWidgetPositionLockedCheckBox.IsChecked == true,
            BackupWidgetUseSpecificStartPosition = useSpecificStartPosition,
            BackupWidgetLeft = backupWidgetLeft,
            BackupWidgetTop = backupWidgetTop,
            ConfirmBeforeDelete = ConfirmBeforeDeleteCheckBox.IsChecked == true,
            ConfirmBeforeClearLogs = ConfirmBeforeClearLogsCheckBox.IsChecked == true,
            ConfirmBeforePauseResume = ConfirmBeforePauseResumeCheckBox.IsChecked == true,
        };
        if (!_applySettings(updatedSettings))
        {
            return;
        }

        Settings = updatedSettings;
        if (closeAfterApply)
        {
            DialogResult = true;
        }
    }

    private void Digits_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = e.Text.Any(character => !char.IsDigit(character));
    }

    private void WidgetCurrentPositionButton_Click(object sender, RoutedEventArgs e)
    {
        var position = _getCurrentWidgetPosition();
        BackupWidgetLeftTextBox.Text = FormatPosition(position.X);
        BackupWidgetTopTextBox.Text = FormatPosition(position.Y);
    }

    private void WidgetResetPositionButton_Click(object sender, RoutedEventArgs e)
    {
        var position = _resetWidgetPosition();
        BackupWidgetLeftTextBox.Text = FormatPosition(position.X);
        BackupWidgetTopTextBox.Text = FormatPosition(position.Y);
    }

    private void WidgetAppearance_Changed(object sender, RoutedEventArgs e)
    {
        BackupWidgetOpacitySlider.Value = IsAppOrSystemWidgetThemeSelected()
            ? Settings.BackupWidgetAppSystemOpacity
            : Settings.BackupWidgetOpacity;
        PreviewWidgetAppearance();
    }

    private void WidgetOpacitySlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        var opacity = (int)Math.Round(
            BackupWidgetOpacitySlider.Value,
            MidpointRounding.AwayFromZero);
        if (IsAppOrSystemWidgetThemeSelected())
        {
            Settings.BackupWidgetAppSystemOpacity = opacity;
        }
        else
        {
            Settings.BackupWidgetOpacity = opacity;
        }

        PreviewWidgetAppearance();
    }

    private void WidgetSize_Changed(object sender, RoutedEventArgs e)
    {
        _previewWidgetSize(BackupWidgetMediumSizeRadioButton.IsChecked == true
            ? AppSettings.MediumWidgetSize
            : BackupWidgetLargeSizeRadioButton.IsChecked == true
                ? AppSettings.LargeWidgetSize
                : BackupWidgetExtremeSizeRadioButton.IsChecked == true
                    ? AppSettings.ExtremeWidgetSize
                    : AppSettings.SmallWidgetSize);
    }

    private void PreviewWidgetAppearance()
    {
        var theme = BackupWidgetAppThemeRadioButton.IsChecked == true
            ? AppSettings.AppTheme
            : BackupWidgetSystemThemeRadioButton.IsChecked == true
                ? AppSettings.SystemTheme
                : BackupWidgetTransparentDarkThemeRadioButton.IsChecked == true
                    ? AppSettings.TransparentDarkTheme
                    : AppSettings.TransparentLightTheme;
        var opacity = (int)Math.Round(
            BackupWidgetOpacitySlider.Value,
            MidpointRounding.AwayFromZero);
        _previewWidgetAppearance(theme, opacity);
    }

    private bool IsAppOrSystemWidgetThemeSelected() =>
        BackupWidgetAppThemeRadioButton.IsChecked == true
        || BackupWidgetSystemThemeRadioButton.IsChecked == true;

    private static string FormatPosition(double position) =>
        position.ToString("0.##", CultureInfo.InvariantCulture);
}
