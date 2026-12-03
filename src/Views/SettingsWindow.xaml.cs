using System.Globalization;
using System.Windows;
using System.Windows.Input;
using SimpleAutoBackup.Models;
using MessageBox = SimpleAutoBackup.Views.AppDialog;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;

namespace SimpleAutoBackup.Views;

public partial class SettingsWindow : Window
{
    public AppSettings Settings { get; private set; }

    public SettingsWindow(AppSettings currentSettings)
    {
        InitializeComponent();
        Settings = new AppSettings
        {
            StartWithWindows = currentSettings.StartWithWindows,
            MinimizeOnLaunch = currentSettings.MinimizeOnLaunch,
            LogsVisible = currentSettings.LogsVisible,
            LogsWidth = currentSettings.LogsWidth,
            DefaultBackupSlots = currentSettings.DefaultBackupSlots,
            DefaultScheduleDays = currentSettings.DefaultScheduleDays,
            DefaultScheduleHours = currentSettings.DefaultScheduleHours,
            DefaultScheduleMinutes = currentSettings.DefaultScheduleMinutes,
            MinimizeToTray = currentSettings.MinimizeToTray,
            ConfirmBeforeDelete = currentSettings.ConfirmBeforeDelete,
            ConfirmBeforeClearLogs = currentSettings.ConfirmBeforeClearLogs,
        };

        StartWithWindowsCheckBox.IsChecked = Settings.StartWithWindows;
        MinimizeOnLaunchCheckBox.IsChecked = Settings.MinimizeOnLaunch;
        LogsVisibleCheckBox.IsChecked = Settings.LogsVisible;
        MinimizeToTrayCheckBox.IsChecked = Settings.MinimizeToTray;
        ConfirmBeforeDeleteCheckBox.IsChecked = Settings.ConfirmBeforeDelete;
        ConfirmBeforeClearLogsCheckBox.IsChecked = Settings.ConfirmBeforeClearLogs;
        DefaultBackupSlotsTextBox.Text =
            Settings.DefaultBackupSlots.ToString(CultureInfo.InvariantCulture);
        DefaultScheduleDaysTextBox.Text =
            Settings.DefaultScheduleDays.ToString(CultureInfo.InvariantCulture);
        DefaultScheduleHoursTextBox.Text =
            Settings.DefaultScheduleHours.ToString(CultureInfo.InvariantCulture);
        DefaultScheduleMinutesTextBox.Text =
            Settings.DefaultScheduleMinutes.ToString(CultureInfo.InvariantCulture);
    }

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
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
                $"Enter a default slot count from {BackupJob.MinimumBackupSlots} "
                    + $"to {BackupJob.MaximumBackupSlots}.",
                "Invalid default slots",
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
                $"Enter days from 0 to {BackupSchedule.MaximumDays}, hours from 0 to 23, "
                    + "and minutes from 0 to 59.",
                "Invalid default schedule",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        Settings.StartWithWindows = StartWithWindowsCheckBox.IsChecked == true;
        Settings.MinimizeOnLaunch = MinimizeOnLaunchCheckBox.IsChecked == true;
        Settings.LogsVisible = LogsVisibleCheckBox.IsChecked == true;
        Settings.MinimizeToTray = MinimizeToTrayCheckBox.IsChecked == true;
        Settings.ConfirmBeforeDelete = ConfirmBeforeDeleteCheckBox.IsChecked == true;
        Settings.ConfirmBeforeClearLogs = ConfirmBeforeClearLogsCheckBox.IsChecked == true;
        Settings.DefaultBackupSlots = defaultBackupSlots;
        Settings.DefaultScheduleDays = defaultScheduleDays;
        Settings.DefaultScheduleHours = defaultScheduleHours;
        Settings.DefaultScheduleMinutes = defaultScheduleMinutes;
        DialogResult = true;
    }

    private void Digits_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = e.Text.Any(character => !char.IsDigit(character));
    }
}
