using System.Globalization;
using System.Windows;
using System.Windows.Input;
using SimpleAutoBackup.Models;
using SimpleAutoBackup.Services;
using MessageBox = SimpleAutoBackup.Views.AppDialog;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;

namespace SimpleAutoBackup.Views;

public partial class SettingsWindow : Window
{
    private readonly Func<AppSettings, bool> _applySettings;

    public AppSettings Settings { get; private set; }

    public SettingsWindow(AppSettings currentSettings, Func<AppSettings, bool> applySettings)
    {
        InitializeComponent();
        _applySettings = applySettings;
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
            ConfirmBeforeDelete = currentSettings.ConfirmBeforeDelete,
            ConfirmBeforeClearLogs = currentSettings.ConfirmBeforeClearLogs,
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
        ConfirmBeforeDeleteCheckBox.IsChecked = Settings.ConfirmBeforeDelete;
        ConfirmBeforeClearLogsCheckBox.IsChecked = Settings.ConfirmBeforeClearLogs;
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
            ConfirmBeforeDelete = ConfirmBeforeDeleteCheckBox.IsChecked == true,
            ConfirmBeforeClearLogs = ConfirmBeforeClearLogsCheckBox.IsChecked == true,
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
}
