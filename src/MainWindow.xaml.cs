using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Navigation;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using SimpleAutoBackup.Models;
using SimpleAutoBackup.Services;
using SimpleAutoBackup.Views;
using Forms = System.Windows.Forms;
using Button = System.Windows.Controls.Button;
using MessageBox = SimpleAutoBackup.Views.AppDialog;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace SimpleAutoBackup;

public partial class MainWindow : Window
{
    private const double MinimumLogsWidth = 220;
    private const string WindowsRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string WindowsRunValueName = "SimpleAutoBackup";
    private readonly BackupDataService _dataService;
    private readonly AppSettingsService _settingsService;
    private readonly DispatcherTimer _nextBackupTimer = new()
    {
        Interval = TimeSpan.FromSeconds(1),
    };
    private readonly DispatcherTimer _statusWidgetPositionSaveTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(400),
    };
    private readonly HashSet<string> _activeBackupJobIds = new(StringComparer.Ordinal);
    private System.Drawing.Icon? _trayIconImage;
    private readonly Forms.NotifyIcon _trayIcon;
    private readonly Forms.ToolStripMenuItem _trayOpenMenuItem;
    private readonly Forms.ToolStripMenuItem _trayExitMenuItem;

    private AppSettings _settings;
    private BackupStatusWidget? _statusWidget;
    private CancellationTokenSource? _activeBackupCancellation;
    private List<BackupJob> _jobs = [];
    private BackupJob? _currentJob;
    private BackupJob? _activeBackupJob;
    private string? _previewWidgetTheme;
    private int? _previewWidgetOpacity;
    private BackupProgress? _lastWidgetProgress;
    private bool _backupCancellationRequested;
    private bool _checkingScheduledBackups;
    private bool _isHiddenToTray;
    private bool _allowExit;
    private bool _interruptedBackupsChecked;
    private volatile bool _systemEnding;

    public MainWindow()
    {
        InitializeComponent();
        _nextBackupTimer.Tick += ScheduleTimer_Tick;
        _statusWidgetPositionSaveTimer.Tick += StatusWidgetPositionSaveTimer_Tick;

        var dataRoot = ProjectPaths.FindDataRoot();
        _dataService = new BackupDataService(dataRoot);
        _settingsService = new AppSettingsService(dataRoot);
        try
        {
            _settings = _settingsService.Load();
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                $"Could not load settings: {error.Message}",
                "Settings error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            _settings = AppSettings.CreateDefault();
        }
        LocalizationService.Instance.SetLanguage(_settings.Language);
        ThemeService.Apply(System.Windows.Application.Current, _settings.Theme);
        _trayIconImage = null;
        _trayIcon = new Forms.NotifyIcon
        {
            Text = LocalizationService.Instance["AppTitle"],
            Visible = false,
        };
        SyncHeaderLogo();
        var trayMenu = new Forms.ContextMenuStrip();
        _trayOpenMenuItem = new Forms.ToolStripMenuItem(LocalizationService.Instance["TrayOpen"]);
        _trayOpenMenuItem.Click += (_, _) => RestoreFromTray();
        _trayExitMenuItem = new Forms.ToolStripMenuItem(LocalizationService.Instance["TrayExit"]);
        _trayExitMenuItem.Click += (_, _) => ExitFromTray();
        trayMenu.Items.Add(_trayOpenMenuItem);
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        trayMenu.Items.Add(_trayExitMenuItem);
        _trayIcon.ContextMenuStrip = trayMenu;
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        StateChanged += MainWindow_StateChanged;
        Closed += MainWindow_Closed;
        SystemEvents.SessionEnding += SystemEvents_SessionEnding;
        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;

        if (_settings.StartWithWindows)
        {
            try
            {
                SetWindowsStartupRegistration(enabled: true);
            }
            catch (Exception error) when (
                error is IOException
                    or UnauthorizedAccessException
                    or System.Security.SecurityException
                    or PlatformNotSupportedException)
            {
                MessageBox.Show(
                    this,
                    $"Could not register the app to start with Windows: {error.Message}",
                    "Startup setting error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        ApplyLogsVisibility();
        LoadJobs();
        _nextBackupTimer.Start();
        UpdateStatusWidgetVisibility();
        UpdateStatusWidget();
    }

    private void LoadJobs()
    {
        try
        {
            _jobs = _dataService.LoadJobs();
            foreach (var job in _jobs.Where(job =>
                         job.Schedule.Enabled
                         && string.IsNullOrWhiteSpace(job.Schedule.NextRunAt)))
            {
                job.Schedule.NextRunAt = DateTimeOffset.Now
                    .Add(job.Schedule.Interval)
                    .ToString("O", CultureInfo.InvariantCulture);
                try
                {
                    _dataService.SaveJob(job);
                }
                catch (Exception error) when (
                    error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    job.Schedule.NextRunAt = null;
                    MessageBox.Show(
                        this,
                        $"Could not initialize the schedule for \"{job.Name}\": {error.Message}",
                        "Schedule error",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }

            JobsGrid.ItemsSource = _jobs;
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                $"Could not load backup jobs: {error.Message}",
                "Backup jobs error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            _jobs = [];
            JobsGrid.ItemsSource = _jobs;
        }

        RefreshLogs();
        UpdateStatusWidget();
    }

    private void RefreshLogs()
    {
        var rows = new List<LogRow>();
        var errors = new List<string>();
        if (_currentJob is { } currentJob)
        {
            try
            {
                rows.AddRange(_dataService.LoadLogs(currentJob.Id)
                    .Select(log => new LogRow(log, $"{currentJob.Name}: {log.Message}")));
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                errors.Add($"{currentJob.Name}: {error.Message}");
            }
        }
        else
        {
            var jobNames = _jobs.ToDictionary(job => job.Id, job => job.Name, StringComparer.Ordinal);
            try
            {
                var allLogs = _dataService.LoadAllLogs();
                foreach (var item in allLogs)
                {
                    if (TryGetDeletedJobName(item.Entry.Message, out var deletedJobName))
                    {
                        jobNames[item.JobId] = deletedJobName;
                    }
                }

                rows.AddRange(allLogs.Select(item =>
                {
                    var message = item.Entry.Message;
                    if (!TryGetDeletedJobName(message, out _)
                        && jobNames.TryGetValue(item.JobId, out var jobName))
                    {
                        message = $"{jobName}: {message}";
                    }

                    return new LogRow(item.Entry, message);
                }));
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                errors.Add(error.Message);
            }
        }

        LogsGrid.ItemsSource = rows
            .OrderByDescending(row => row.SortTime)
            .ToList();
        LogScopeText.Text = _currentJob is not null
            ? LocalizationService.Instance.Format("LogsThisJob", _currentJob.Name)
            : LocalizationService.Instance["LogsAllJobs"];
        if (errors.Count > 0)
        {
            MessageBox.Show(
                this,
                $"Could not load backup logs:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}",
                "Backup logs error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static bool TryGetDeletedJobName(string message, out string jobName)
    {
        const string prefix = "Job deleted: ";
        if (message.StartsWith(prefix, StringComparison.Ordinal)
            && message.EndsWith(".", StringComparison.Ordinal)
            && message.Length > prefix.Length + 1)
        {
            jobName = message[prefix.Length..^1];
            return true;
        }

        const string suffix = ": Job deleted";
        if (message.EndsWith(suffix, StringComparison.Ordinal)
            && message.Length > suffix.Length)
        {
            jobName = message[..^suffix.Length];
            return true;
        }

        jobName = "";
        return false;
    }

    private void ShowJobDetails(BackupJob job)
    {
        _currentJob = job;
        var jobIndex = _jobs.FindIndex(existing => existing.Id == job.Id);
        if (jobIndex >= 0)
        {
            _jobs[jobIndex] = job;
        }

        HomePanel.Visibility = Visibility.Collapsed;
        DetailsPanel.Visibility = Visibility.Visible;
        PageTitle.Text = job.Name;
        PageSubtitle.Text = LocalizationService.Instance.Format(
            "CreatedAt",
            FormatCreatedAt(job.CreatedAt));
        SourceLabel.Text = LocalizationService.Instance[
            job.SourceIsFile ? "SourceFileLabel" : "SourceFolderLabel"];
        JobNameTextBox.Text = job.Name;
        JobSourceTextBox.Text = job.Source;
        JobDestinationTextBox.Text = job.Destination;
        var usesSevenZip = job.ArchiveFormat == BackupJob.SevenZipArchiveFormat;
        JobSevenZipArchiveRadioButton.IsChecked = usesSevenZip;
        JobZipArchiveRadioButton.IsChecked = !usesSevenZip;
        UpdateArchivePasswordStatus(job);
        UpdateCurrentJobPauseButton(job);
        LastRunValue.Text = FormatLastRun(job.LastRun);

        DaysTextBox.Text = job.Schedule.Days.ToString("00", CultureInfo.InvariantCulture);
        HoursTextBox.Text = job.Schedule.Hours.ToString("00", CultureInfo.InvariantCulture);
        MinutesTextBox.Text = job.Schedule.Minutes.ToString("00", CultureInfo.InvariantCulture);
        BackupSlotsTextBox.Text = job.BackupSlots.ToString(CultureInfo.InvariantCulture);
        UpdateNextBackupCountdown();
        RefreshLogs();
    }

    private void ShowJobs()
    {
        _currentJob = null;
        HomePanel.Visibility = Visibility.Visible;
        DetailsPanel.Visibility = Visibility.Collapsed;
        PageTitle.Text = LocalizationService.Instance["AppTitle"];
        PageSubtitle.Text = LocalizationService.Instance["AppSubtitle"];
        LoadJobs();
    }

    private static bool SourceExists(BackupJob job) =>
        job.SourceIsFile ? File.Exists(job.Source) : Directory.Exists(job.Source);

    private static string SourceTypeName(BackupJob job) =>
        job.SourceIsFile ? "file" : "folder";

    private void OpenSelectedJob()
    {
        if (JobsGrid.SelectedItem is not BackupJob selectedJob)
        {
            return;
        }

        try
        {
            var job = _dataService.LoadJob(selectedJob.Id);
            if (!SourceExists(job))
            {
                var sourceType = SourceTypeName(job);
                var choice = AppDialog.ShowMissingSource(
                    this,
                    $"The source {sourceType} for \"{job.Name}\" can't be found. "
                        + $"Choose an existing source {sourceType} to open this job.",
                    $"Source {sourceType} missing");
                if (choice == MissingSourceChoice.Delete)
                {
                    DeleteJob(job, returnToJobsPage: false);
                    return;
                }

                if (choice != MissingSourceChoice.Edit || !EditJob(job))
                {
                    return;
                }
            }

            ShowJobDetails(job);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                $"Could not open backup job: {error.Message}",
                "Backup job error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            LoadJobs();
        }
    }

    private bool EditJob(BackupJob job)
    {
        var dialog = new CreateJobWindow(job) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        return SaveJobEdits(
            job,
            dialog.JobName,
            dialog.SourcePath,
            dialog.DestinationFolder,
            dialog.SourceIsFile,
            dialog.ArchiveFormat,
            dialog.ArchivePassword,
            dialog.AdditionalDestinationFolders);
    }

    private bool SaveJobEdits(
        BackupJob job,
        string name,
        string source,
        string destination,
        bool sourceIsFile,
        string archiveFormat,
        string? archivePassword = null,
        IReadOnlyList<string>? additionalDestinations = null)
    {
        var updatedAdditionalDestinations = additionalDestinations ?? job.AdditionalDestinations;
        var changedItems = new List<string>();
        var nameChanged = !string.Equals(job.Name, name, StringComparison.Ordinal);
        if (nameChanged)
        {
            changedItems.Add("job name");
        }

        if (job.SourceIsFile != sourceIsFile
            || !string.Equals(job.Source, source, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                job.Destination,
                destination,
                StringComparison.OrdinalIgnoreCase)
            || !job.AdditionalDestinations.SequenceEqual(
                updatedAdditionalDestinations,
                StringComparer.OrdinalIgnoreCase))
        {
            changedItems.Add("source/backup locations");
        }

        if (!string.Equals(job.ArchiveFormat, archiveFormat, StringComparison.Ordinal))
        {
            changedItems.Add("archive format");
        }

        try
        {
            _dataService.UpdateJob(
                job,
                name,
                source,
                destination,
                sourceIsFile,
                archiveFormat,
                archivePassword,
                additionalDestinations: updatedAdditionalDestinations);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                $"Could not update the backup job: {error.Message}",
                "Job update error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }

        if (changedItems.Count > 0)
        {
            try
            {
                var message = nameChanged && changedItems.Count == 1
                    ? "Job renamed."
                    : $"Job updated: {string.Join(" and ", changedItems)}.";
                _dataService.RecordLog(job.Id, message);
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                MessageBox.Show(
                    this,
                    $"The job was saved, but the change could not be logged: {error.Message}",
                    "Job update log error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        return true;
    }

    private void ChangePasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is not { } job)
        {
            return;
        }

        var dialog = new ChangePasswordWindow(
            !string.IsNullOrWhiteSpace(job.ArchivePasswordProtected))
        {
            Owner = this,
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            _dataService.SetArchivePassword(job, dialog.RemovePassword ? null : dialog.NewPassword);
            UpdateArchivePasswordStatus(job);
            RefreshLogs();
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                error.Message,
                LocalizationService.Instance["PasswordProtection"],
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void EditJobSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is { } job && EditJob(job))
        {
            ShowJobDetails(job);
            RefreshLogs();
        }
    }

    private void SaveJobChangesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is not { } job)
        {
            return;
        }

        if (SaveJobEdits(
                job,
                JobNameTextBox.Text,
                JobSourceTextBox.Text,
                JobDestinationTextBox.Text,
                job.SourceIsFile,
                job.ArchiveFormat))
        {
            ShowJobDetails(job);
            JobsGrid.Items.Refresh();
            RefreshLogs();
        }
    }

    private void ResetJobChangesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is not { } job)
        {
            return;
        }

        JobNameTextBox.Text = job.Name;
        JobSourceTextBox.Text = job.Source;
        JobDestinationTextBox.Text = job.Destination;
    }

    private void UpdateArchivePasswordStatus(BackupJob job)
    {
        ArchivePasswordStatusValue.Text = LocalizationService.Instance[
            string.IsNullOrWhiteSpace(job.ArchivePasswordProtected) ? "No" : "Yes"];
    }

    private void CreateJobButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new CreateJobWindow(_settings.DefaultArchiveFormat) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            _dataService.CreateJob(
                dialog.JobName,
                dialog.SourcePath,
                dialog.DestinationFolder,
                backupSlots: _settings.DefaultBackupSlots,
                defaultSchedule: new BackupSchedule
                {
                    Days = _settings.DefaultScheduleDays,
                    Hours = _settings.DefaultScheduleHours,
                    Minutes = _settings.DefaultScheduleMinutes,
                },
                sourceIsFile: dialog.SourceIsFile,
                archiveFormat: dialog.ArchiveFormat,
                archivePassword: dialog.ArchivePassword,
                additionalDestinations: dialog.AdditionalDestinationFolders);
            LoadJobs();
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                $"Could not create backup job: {error.Message}",
                "Backup job error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            LoadJobs();
        }
    }

    private void DeleteCurrentJobButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is not null)
        {
            DeleteJob(_currentJob, returnToJobsPage: true);
        }
    }

    private void JobListDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not BackupJob job)
        {
            return;
        }

        if (_activeBackupJobIds.Contains(job.Id))
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance["CannotDeleteActiveBackup"],
                LocalizationService.Instance["BackupInProgress"],
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        DeleteJob(job, returnToJobsPage: false);
    }

    private void JobListPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is BackupJob job)
        {
            ToggleScheduledBackupsPause(job);
        }
    }

    private void CurrentJobPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is { } job)
        {
            ToggleScheduledBackupsPause(job);
        }
    }

    private void ToggleScheduledBackupsPause(BackupJob job)
    {
        if (!job.Schedule.Enabled)
        {
            return;
        }

        var wasPaused = job.Schedule.IsPaused;
        if (_settings.ConfirmBeforePauseResume)
        {
            var message = LocalizationService.Instance.Format(
                wasPaused ? "ConfirmResumeScheduledBackups" : "ConfirmPauseScheduledBackups",
                job.Name);
            var answer = MessageBox.Show(
                this,
                message,
                LocalizationService.Instance["PauseResumeConfirmation"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
        }

        job.Schedule.IsPaused = !wasPaused;
        try
        {
            _dataService.SaveJob(job);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            job.Schedule.IsPaused = wasPaused;
            MessageBox.Show(
                this,
                $"Could not update the backup schedule: {error.Message}",
                LocalizationService.Instance["ScheduleError"],
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        if (_currentJob?.Id == job.Id)
        {
            UpdateCurrentJobPauseButton(job);
        }

        JobsGrid.Items.Refresh();
        UpdateNextBackupCountdown();
    }

    private void UpdateCurrentJobPauseButton(BackupJob job)
    {
        CurrentJobPauseText.Visibility = job.Schedule.IsPaused
            ? Visibility.Collapsed
            : Visibility.Visible;
        CurrentJobResumeText.Visibility = job.Schedule.IsPaused
            ? Visibility.Visible
            : Visibility.Collapsed;
        CurrentJobPauseButton.IsEnabled = job.Schedule.Enabled;
    }

    private void DeleteJob(BackupJob job, bool returnToJobsPage)
    {
        if (_settings.ConfirmBeforeDelete)
        {
            var answer = MessageBox.Show(
                this,
                $"Delete \"{job.Name}\" backup job?{Environment.NewLine}{Environment.NewLine}"
                    + "This only removes the backup schedule. Your actual files are safe.",
                "Delete backup job",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
        }

        try
        {
            _dataService.DeleteJob(job);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                $"Could not fully delete the backup job: {error.Message}",
                "Delete job error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        if (returnToJobsPage)
        {
            ShowJobs();
        }
        else
        {
            LoadJobs();
        }
    }

    private void ClearLogsButton_Click(object sender, RoutedEventArgs e)
    {
        var scope = _currentJob?.Name ?? "all jobs";
        if (_settings.ConfirmBeforeClearLogs)
        {
            var answer = MessageBox.Show(
                this,
                $"Clear activity logs for {scope}? This cannot be undone.",
                "Clear logs",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
        }

        try
        {
            _dataService.ClearLogs(_currentJob?.Id);
            RefreshLogs();
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                $"Could not clear logs: {error.Message}",
                "Clear logs error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void JobsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        OpenSelectedJob();
    }

    private void JobsGrid_PreviewKeyDown(
        object sender,
        System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenSelectedJob();
            e.Handled = true;
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        ShowJobs();
    }

    private void SaveScheduleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is not { } job)
        {
            return;
        }

        if (!int.TryParse(DaysTextBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
            || days > BackupSchedule.MaximumDays
            || !int.TryParse(HoursTextBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || hours > 23
            || !int.TryParse(MinutesTextBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || minutes > 59)
        {
            MessageBox.Show(
                this,
                $"Enter days from 0 to {BackupSchedule.MaximumDays}, hours from 0 to 23, and minutes from 0 to 59.",
                "Invalid schedule",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var oldSchedule = job.Schedule;
        var enabled = days > 0 || hours > 0 || minutes > 0;
        job.Schedule = new BackupSchedule
        {
            Enabled = enabled,
            Days = days,
            Hours = hours,
            Minutes = minutes,
            IsPaused = enabled && oldSchedule.IsPaused,
            NextRunAt = enabled
                ? DateTimeOffset.Now.Add(new TimeSpan(days, hours, minutes, 0))
                    .ToString("O", CultureInfo.InvariantCulture)
                : null,
        };
        try
        {
            _dataService.SaveJob(job);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            job.Schedule = oldSchedule;
            ShowJobDetails(job);
            MessageBox.Show(
                this,
                $"Could not save schedule: {error.Message}",
                "Schedule error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        try
        {
            _dataService.RecordLog(job.Id, $"Schedule changed to {DescribeSchedule(job.Schedule)}.");
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                $"The schedule was saved, but its log could not be saved: {error.Message}",
                "Schedule log error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        RefreshLogs();
        UpdateNextBackupCountdown();
    }

    private void SaveBackupSlotsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is not { } job)
        {
            return;
        }

        if (!int.TryParse(
                BackupSlotsTextBox.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var backupSlots)
            || backupSlots < BackupJob.MinimumBackupSlots
            || backupSlots > BackupJob.MaximumBackupSlots)
        {
            MessageBox.Show(
                this,
                $"Enter a backup slot count from {BackupJob.MinimumBackupSlots} to {BackupJob.MaximumBackupSlots}.",
                "Invalid backup slots",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var oldBackupSlots = job.BackupSlots;
        job.BackupSlots = backupSlots;
        try
        {
            _dataService.SaveJob(job);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            job.BackupSlots = oldBackupSlots;
            ShowJobDetails(job);
            MessageBox.Show(
                this,
                $"Could not save backup slots: {error.Message}",
                "Backup slots error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        try
        {
            _dataService.RecordLog(job.Id, $"Backup slots changed to {job.BackupSlots}.");
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                $"The backup slot setting was saved, but its log could not be saved: {error.Message}",
                "Backup slots log error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        RefreshLogs();
    }

    private void SaveArchiveFormatButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is not { } job)
        {
            return;
        }

        var archiveFormat = JobSevenZipArchiveRadioButton.IsChecked == true
            ? BackupJob.SevenZipArchiveFormat
            : BackupJob.ZipArchiveFormat;
        if (string.Equals(job.ArchiveFormat, archiveFormat, StringComparison.Ordinal))
        {
            return;
        }

        var oldArchiveFormat = job.ArchiveFormat;
        job.ArchiveFormat = archiveFormat;
        try
        {
            _dataService.SaveJob(job);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            job.ArchiveFormat = oldArchiveFormat;
            ShowJobDetails(job);
            MessageBox.Show(
                this,
                $"Could not save archive format: {error.Message}",
                "Archive format error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        try
        {
            var formatName = LocalizationService.Instance[
                archiveFormat == BackupJob.SevenZipArchiveFormat ? "Format7z" : "FormatZip"];
            _dataService.RecordLog(job.Id, $"Archive format changed to {formatName}.");
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                $"The archive format was saved, but its log could not be saved: {error.Message}",
                "Archive format log error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        JobsGrid.Items.Refresh();
        RefreshLogs();
    }

    private void ScheduleDigits_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = e.Text.Any(character => !char.IsDigit(character));
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_systemEnding)
        {
            return;
        }

        if (_statusWidget is { } widget)
        {
            StatusWidget_PositionChanged(widget, EventArgs.Empty);
        }

        if (_allowExit)
        {
            if (_activeBackupJobIds.Count > 0)
            {
                _allowExit = false;
                e.Cancel = true;
                if (_isHiddenToTray)
                {
                    RestoreFromTray();
                }

                MessageBox.Show(
                    this,
                    "Wait for the current backup to finish before exiting the app.",
                    "Backup in progress",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            return;
        }

        if (_settings.MinimizeToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        if (_activeBackupJobIds.Count > 0)
        {
            e.Cancel = true;
            MessageBox.Show(
                this,
                "Wait for the current backup to finish before closing the app.",
                "Backup in progress",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private void SystemEvents_SessionEnding(object? sender, SessionEndingEventArgs e)
    {
        _systemEnding = true;
        try
        {
            _activeBackupCancellation?.Cancel();
        }
        catch (AggregateException error)
        {
            var message = error.Flatten().Message;
            Dispatcher.BeginInvoke(new Action(() =>
                MessageBox.Show(
                    this,
                    $"A backup cancellation callback failed during shutdown: {message}",
                    "Backup cancellation warning",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning)));
        }
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == System.Windows.WindowState.Minimized && _settings.MinimizeToTray)
        {
            HideToTray();
        }
    }

    private void HideToTray()
    {
        if (_isHiddenToTray)
        {
            return;
        }

        _isHiddenToTray = true;
        ShowInTaskbar = false;
        _trayIcon.Visible = true;
        Hide();
    }

    private void RestoreFromTray()
    {
        if (!_isHiddenToTray)
        {
            return;
        }

        _isHiddenToTray = false;
        _trayIcon.Visible = false;
        ShowInTaskbar = true;
        Show();
        WindowState = System.Windows.WindowState.Normal;
        Activate();
    }

    public void ActivateFromSecondInstance()
    {
        if (_isHiddenToTray)
        {
            RestoreFromTray();
        }
        else
        {
            if (WindowState == System.Windows.WindowState.Minimized)
            {
                WindowState = System.Windows.WindowState.Normal;
            }

            if (!IsVisible)
            {
                ShowInTaskbar = true;
                Show();
            }

            Activate();
        }

        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ExitFromTray()
    {
        _allowExit = true;
        Close();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        SystemEvents.SessionEnding -= SystemEvents_SessionEnding;
        SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
        _nextBackupTimer.Stop();
        _statusWidget?.Close();
        _trayIcon.Visible = false;
        _trayIcon.ContextMenuStrip?.Dispose();
        _trayIcon.Dispose();
        _trayIconImage?.Dispose();
    }

    private void SyncHeaderLogo()
    {
        var isDark = ThemeService.IsDarkTheme(_settings.Theme);
        HeaderLogo.Source = new System.Windows.Media.Imaging.BitmapImage(
            new Uri(ThemeService.GetLogoPngResource(_settings.Theme), UriKind.Absolute));
        HeaderLogoBorder.Background = new System.Windows.Media.SolidColorBrush(
            isDark
                ? System.Windows.Media.Color.FromRgb(0x10, 0x10, 0x10)
                : System.Windows.Media.Colors.White);

        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
            new Uri(ThemeService.GetLogoIcoResource(_settings.Theme), UriKind.Absolute));

        var iconResource = System.Windows.Application.GetResourceStream(
            new Uri(ThemeService.GetLogoIcoResource(_settings.Theme), UriKind.Absolute));
        if (iconResource is not null)
        {
            var newTrayIconImage = new System.Drawing.Icon(iconResource.Stream);
            _trayIconImage?.Dispose();
            _trayIconImage = newTrayIconImage;
            _trayIcon.Icon = newTrayIconImage;
        }
    }

    private void SystemEvents_UserPreferenceChanged(
        object? sender,
        UserPreferenceChangedEventArgs e)
    {
        if (_settings.Theme == AppSettings.SystemTheme
            || GetEffectiveWidgetTheme() == AppSettings.SystemTheme)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_settings.Theme == AppSettings.SystemTheme)
                {
                    ThemeService.Apply(System.Windows.Application.Current, _settings.Theme);
                    SyncHeaderLogo();
                }

                if (_statusWidget is { } widget
                    && GetEffectiveWidgetTheme() == AppSettings.SystemTheme)
                {
                    ThemeService.Apply(widget, GetEffectiveWidgetTheme());
                }
            }));
        }
    }

    private async void CreateBackupNowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is { } job)
        {
            if (_activeBackupJobIds.Contains(job.Id))
            {
                RequestBackupCancellation();
                return;
            }

            await RunBackupAsync(job, isScheduled: false);
        }
    }

    private async void ScheduleTimer_Tick(object? sender, EventArgs e)
    {
        UpdateNextBackupCountdown();
        if (_checkingScheduledBackups || _activeBackupJobIds.Count > 0)
        {
            return;
        }

        var dueJob = _jobs.FirstOrDefault(job =>
        {
            var nextRun = GetNextBackupTime(job);
            return nextRun is { } scheduledAt && scheduledAt <= DateTimeOffset.Now;
        });
        if (dueJob is null)
        {
            return;
        }

        _checkingScheduledBackups = true;
        try
        {
            await RunBackupAsync(dueJob, isScheduled: true);
        }
        finally
        {
            _checkingScheduledBackups = false;
            UpdateNextBackupCountdown();
        }
    }

    private async Task RunBackupAsync(BackupJob job, bool isScheduled)
    {
        if (_activeBackupJobIds.Count > 0)
        {
            if (!isScheduled)
            {
                MessageBox.Show(
                    this,
                    "Another backup is already in progress. Wait for it to finish before starting another.",
                    "Backup in progress",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            return;
        }

        if (!_activeBackupJobIds.Add(job.Id))
        {
            return;
        }

        _backupCancellationRequested = false;
        _activeBackupJob = job;
        UpdateBackupCancellationControls();
        UpdateActiveBackupBanner();
        var isCurrentJob = false;
        object? originalContent = null;
        try
        {
            if (!SourceExists(job))
            {
                var sourceType = SourceTypeName(job);
                var choice = AppDialog.ShowMissingSource(
                    this,
                    $"The source {sourceType} for \"{job.Name}\" can't be found. "
                        + $"Choose an existing source {sourceType} before creating a backup.",
                    $"Source {sourceType} missing");
                if (choice == MissingSourceChoice.Delete)
                {
                    DeleteJob(job, returnToJobsPage: _currentJob?.Id == job.Id);
                    if (isScheduled && _jobs.Any(existing => existing.Id == job.Id))
                    {
                        RecordScheduledSkip(job);
                    }

                    return;
                }

                if (choice != MissingSourceChoice.Edit || !EditJob(job))
                {
                    if (isScheduled)
                    {
                        RecordScheduledSkip(job);
                    }

                    return;
                }

                if (_currentJob?.Id == job.Id)
                {
                    ShowJobDetails(job);
                }
            }

            isCurrentJob = _currentJob?.Id == job.Id;
            if (isCurrentJob)
            {
                originalContent = CreateBackupNowButton.Content;
                CreateBackupNowButton.IsEnabled = false;
                CreateBackupNowButton.Content = LocalizationService.Instance["CreatingBackup"];
                DetailsPanel.IsEnabled = false;
            }

            _lastWidgetProgress = null;
            UpdateStatusWidget();

            BackupDataService.BackupArchiveResult backupResult;
            try
            {
                backupResult = await CreateBackupArchiveWithProgressAsync(job, isScheduled);
            }
            catch (OperationCanceledException)
            {
                if (!_systemEnding)
                {
                    RecordBackupCancelled(job, isScheduled);
                }

                return;
            }
            catch (Exception error) when (
                error is IOException
                    or UnauthorizedAccessException
                    or InvalidDataException
                    or ArgumentException
                    or NotSupportedException
                    or System.Security.SecurityException)
            {
                RecordBackupFailure(job, error, isScheduled);
                return;
            }

            var completedAt = DateTimeOffset.Now;
            job.LastRun = completedAt.ToString("O", CultureInfo.InvariantCulture);
            if (job.Schedule.Enabled)
            {
                job.Schedule.NextRunAt = completedAt
                    .Add(job.Schedule.Interval)
                    .ToString("O", CultureInfo.InvariantCulture);
            }

            var saveErrors = backupResult.RetentionWarnings.ToList();
            try
            {
                _dataService.SaveJob(job);
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                saveErrors.Add($"Backup details could not be saved: {error.Message}");
            }

            try
            {
                _dataService.RecordLog(
                    job.Id,
                    $"{(isScheduled ? "Automatic" : "Manual")} backup completed:"
                    + $"{Environment.NewLine}{string.Join(Environment.NewLine, backupResult.ArchivePaths)}");
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                saveErrors.Add($"The completion could not be written to the log: {error.Message}");
            }

            foreach (var deletedArchive in backupResult.DeletedArchives)
            {
                try
                {
                    _dataService.RecordLog(
                        job.Id,
                        $"Old backup removed: {Path.GetFileName(deletedArchive)}");
                }
                catch (Exception error) when (
                    error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    saveErrors.Add($"A removed backup could not be logged: {error.Message}");
                }
            }

            foreach (var retentionWarning in backupResult.RetentionWarnings)
            {
                try
                {
                    _dataService.RecordLog(job.Id, $"Backup retention warning: {retentionWarning}");
                }
                catch (Exception error) when (
                    error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    saveErrors.Add($"A retention warning could not be logged: {error.Message}");
                }
            }

            if (isCurrentJob)
            {
                LastRunValue.Text = FormatLastRun(job.LastRun);
            }

            RefreshLogs();
            UpdateNextBackupCountdown();
            if (!isScheduled)
            {
                var heading = saveErrors.Count == 0
                    ? "Backup created successfully:"
                    : "Backup created at:";
                var archivePaths = string.Join(Environment.NewLine, backupResult.ArchivePaths);
                var details = saveErrors.Count == 0
                    ? archivePaths
                    : $"{archivePaths}{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, saveErrors)}";
                if (backupResult.DeletedArchives.Count > 0)
                {
                    details += $"{Environment.NewLine}{Environment.NewLine}"
                        + $"Removed {backupResult.DeletedArchives.Count} older backup(s) to keep the newest "
                        + $"{job.BackupSlots}.";
                }

                MessageBox.Show(
                    this,
                    $"{heading}{Environment.NewLine}{details}",
                    saveErrors.Count == 0 ? "Backup complete" : "Backup completed with warnings",
                    MessageBoxButton.OK,
                    saveErrors.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            else if (saveErrors.Count > 0)
            {
                MessageBox.Show(
                    this,
                    $"The scheduled backup was created at:{Environment.NewLine}"
                        + $"{string.Join(Environment.NewLine, backupResult.ArchivePaths)}"
                        + $"{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, saveErrors)}",
                    "Scheduled backup completed with warnings",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        finally
        {
            _activeBackupJobIds.Remove(job.Id);
            _activeBackupJob = null;
            _lastWidgetProgress = null;
            _backupCancellationRequested = false;
            UpdateBackupCancellationControls();
            UpdateActiveBackupBanner();
            UpdateStatusWidget();
            if (isCurrentJob)
            {
                DetailsPanel.IsEnabled = true;
                CreateBackupNowButton.Content = originalContent;
                CreateBackupNowButton.IsEnabled = true;
            }
        }
    }

    private async Task<BackupDataService.BackupArchiveResult> CreateBackupArchiveWithProgressAsync(
        BackupJob job,
        bool isScheduled)
    {
        using var cancellationSource = new CancellationTokenSource();
        _activeBackupCancellation = cancellationSource;
        UpdateBackupCancellationControls();
        UpdateStatusWidget();
        if (_systemEnding)
        {
            RequestBackupCancellation();
        }

        var progress = new Progress<BackupProgress>(backupProgress =>
        {
            if (_activeBackupJobIds.Contains(job.Id))
            {
                _lastWidgetProgress = backupProgress;
            }
        });

        try
        {
            return await Task.Run(
                () => _dataService.CreateBackupArchive(
                    job,
                    isAutomatic: isScheduled,
                    progress,
                    cancellationSource.Token),
                cancellationSource.Token);
        }
        catch (Exception error) when (
            cancellationSource.IsCancellationRequested
                && ContainsCancellation(error))
        {
            throw new OperationCanceledException(
                "The backup was cancelled.",
                error,
                cancellationSource.Token);
        }
        finally
        {
            if (ReferenceEquals(_activeBackupCancellation, cancellationSource))
            {
                _activeBackupCancellation = null;
                UpdateBackupCancellationControls();
            }
        }
    }

    private void RequestBackupCancellation()
    {
        var cancellation = _activeBackupCancellation;
        if (cancellation is null || cancellation.IsCancellationRequested)
        {
            return;
        }

        _backupCancellationRequested = true;
        UpdateBackupCancellationControls();
        UpdateActiveBackupBanner();
        UpdateStatusWidget();
        try
        {
            cancellation.Cancel();
        }
        catch (AggregateException error)
        {
            MessageBox.Show(
                this,
                $"Cancellation was requested, but a cancellation callback failed: "
                    + error.Flatten().Message,
                "Backup cancellation warning",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void CancelActiveBackupButton_Click(object sender, RoutedEventArgs e)
    {
        RequestBackupCancellation();
    }

    private void UpdateBackupCancellationControls()
    {
        var isBackupActive = _activeBackupJobIds.Count > 0;
        var canCancel = isBackupActive && _activeBackupCancellation is not null;
        ActiveBackupBanner.Visibility = isBackupActive
            ? Visibility.Visible
            : Visibility.Collapsed;
        CancelActiveBackupButton.Visibility = canCancel
            ? Visibility.Visible
            : Visibility.Collapsed;
        CancelActiveBackupButton.IsEnabled = canCancel && !_backupCancellationRequested;
        CancelActiveBackupButton.Content = _backupCancellationRequested
            ? LocalizationService.Instance["CancellingBackup"]
            : LocalizationService.Instance["CancelBackup"];
    }

    private void UpdateActiveBackupBanner()
    {
        var job = _activeBackupJob;
        if (job is null)
        {
            ActiveBackupBanner.Visibility = Visibility.Collapsed;
            NextQueuedBackupText.Visibility = Visibility.Collapsed;
            return;
        }

        ActiveBackupBanner.Visibility = Visibility.Visible;
        ActiveBackupJobNameText.Text = job.Name;
        var progress = _lastWidgetProgress;
        var hasProgress = progress is { TotalBytes: > 0 };
        ActiveBackupStatusText.Text = hasProgress
            ? LocalizationService.Instance.Format(
                "BackupWidgetProgressStatus",
                Math.Clamp(progress!.BytesProcessed * 100d / progress.TotalBytes, 0, 100)
                    .ToString("0", CultureInfo.CurrentCulture))
            : LocalizationService.Instance["PreparingBackup"];
        ActiveBackupProgressBar.IsIndeterminate = !hasProgress;
        ActiveBackupProgressBar.Value = hasProgress
            ? Math.Clamp(progress!.BytesProcessed * 100d / progress.TotalBytes, 0, 100)
            : 0;

        var nextQueuedJob = _jobs.FirstOrDefault(queuedJob =>
            !_activeBackupJobIds.Contains(queuedJob.Id)
            && GetNextBackupTime(queuedJob) is { } nextRun
            && nextRun <= DateTimeOffset.Now);
        if (nextQueuedJob is null)
        {
            NextQueuedBackupText.Visibility = Visibility.Collapsed;
            return;
        }

        NextQueuedBackupText.Text = LocalizationService.Instance.Format(
            "BackupWidgetNextQueued",
            nextQueuedJob.Name);
        NextQueuedBackupText.Visibility = Visibility.Visible;
    }

    private static bool ContainsCancellation(Exception error)
    {
        if (error is OperationCanceledException)
        {
            return true;
        }

        if (error is AggregateException aggregate
            && aggregate.InnerExceptions.Any(ContainsCancellation))
        {
            return true;
        }

        return error.InnerException is { } inner && ContainsCancellation(inner);
    }

    private void RecordBackupCancelled(BackupJob job, bool isScheduled)
    {
        var errors = new List<string>();
        if (isScheduled)
        {
            job.Schedule.NextRunAt = DateTimeOffset.Now
                .Add(job.Schedule.Interval)
                .ToString("O", CultureInfo.InvariantCulture);
            try
            {
                _dataService.SaveJob(job);
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                errors.Add($"The next attempt time could not be saved: {error.Message}");
            }
        }

        try
        {
            _dataService.RecordLog(
                job.Id,
                $"{(isScheduled ? "Automatic" : "Manual")} backup cancelled");
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            errors.Add($"The cancellation could not be written to the log: {error.Message}");
        }

        RefreshLogs();
        UpdateNextBackupCountdown();
        if (errors.Count > 0)
        {
            MessageBox.Show(
                this,
                $"The backup was cancelled, but some details could not be saved:{Environment.NewLine}"
                    + string.Join(Environment.NewLine, errors),
                "Backup cancelled with warnings",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void RecordBackupFailure(BackupJob job, Exception error, bool isScheduled)
    {
        var failureMessage = $"Backup failed: {error.Message}";
        var additionalErrors = new List<string>();
        if (isScheduled)
        {
            job.Schedule.NextRunAt = DateTimeOffset.Now
                .Add(job.Schedule.Interval)
                .ToString("O", CultureInfo.InvariantCulture);
            try
            {
                _dataService.SaveJob(job);
            }
            catch (Exception saveError) when (
                saveError is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                additionalErrors.Add($"The next attempt time could not be saved: {saveError.Message}");
            }
        }

        try
        {
            _dataService.RecordLog(job.Id, failureMessage);
        }
        catch (Exception logError) when (
            logError is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            additionalErrors.Add($"The failure could not be written to the log: {logError.Message}");
        }

        RefreshLogs();
        UpdateNextBackupCountdown();
        var message = additionalErrors.Count == 0
            ? failureMessage
            : $"{failureMessage}{Environment.NewLine}{string.Join(Environment.NewLine, additionalErrors)}";
        MessageBox.Show(
            this,
            message,
            isScheduled ? "Scheduled backup failed" : "Backup failed",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private void RecordScheduledSkip(BackupJob job)
    {
        job.Schedule.NextRunAt = DateTimeOffset.Now
            .Add(job.Schedule.Interval)
            .ToString("O", CultureInfo.InvariantCulture);
        var errors = new List<string>();
        try
        {
            _dataService.SaveJob(job);
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            errors.Add($"The next attempt time could not be saved: {error.Message}");
        }

        try
        {
            _dataService.RecordLog(
                job.Id,
                $"Scheduled backup skipped because the source {SourceTypeName(job)} is missing.");
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            errors.Add($"The skipped backup could not be written to the log: {error.Message}");
        }

        RefreshLogs();
        UpdateNextBackupCountdown();
        if (errors.Count > 0)
        {
            MessageBox.Show(
                this,
                string.Join(Environment.NewLine, errors),
                "Schedule warning",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void UpdateNextBackupCountdown()
    {
        JobsGrid.Items.Refresh();
        UpdateActiveBackupBanner();
        UpdateStatusWidget();
        if (_currentJob is not { } job)
        {
            return;
        }

        if (job.Schedule.IsPaused)
        {
            NextBackupValue.Text = LocalizationService.Instance["Paused"];
            return;
        }

        var nextBackup = GetNextBackupTime(job);
        if (nextBackup is null)
        {
            NextBackupValue.Text = LocalizationService.Instance["NextBackupNotScheduled"];
            return;
        }

        var remaining = nextBackup.Value - DateTimeOffset.Now;
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        var days = (int)remaining.TotalDays;
        var countdown = days > 0
            ? $"{days}d {remaining.Hours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}"
            : $"{(int)remaining.TotalHours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}";
        NextBackupValue.Text = LocalizationService.Instance.Format(
            "NextBackupRemaining",
            countdown,
            nextBackup.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture));
    }

    private static DateTimeOffset? GetNextBackupTime(BackupJob job) =>
        job.Schedule.Enabled
            && !job.Schedule.IsPaused
            && DateTimeOffset.TryParse(
                job.Schedule.NextRunAt,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var nextRun)
                ? nextRun
                : null;

    private void UpdateStatusWidgetVisibility()
    {
        if (!_settings.BackupWidgetEnabled)
        {
            _statusWidget?.Hide();
            return;
        }

        if (_statusWidget is null)
        {
            var position = GetStatusWidgetPosition(
                _settings.BackupWidgetLeft,
                _settings.BackupWidgetTop);
            _statusWidget = new BackupStatusWidget
            {
                Left = position.X,
                Top = position.Y,
            };
            _statusWidget.LocationChanged += StatusWidget_LocationChanged;
            _statusWidget.PositionChanged += StatusWidget_PositionChanged;
            _statusWidget.OpenAppRequested += (_, _) => ActivateFromSecondInstance();
            _statusWidget.CancelRequested += (_, _) => RequestBackupCancellation();
            _statusWidget.OptionsChanged += StatusWidget_OptionsChanged;
            _statusWidget.ConfigurationFailed += (_, error) =>
                System.Windows.MessageBox.Show(
                    this,
                    LocalizationService.Instance.Format(
                        "BackupWidgetConfigurationFailed",
                        error.Message),
                    LocalizationService.Instance["BackupWidgetTitle"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            _statusWidget.DesktopAttachmentFailed += (_, error) =>
                System.Windows.MessageBox.Show(
                    this,
                    LocalizationService.Instance.Format(
                        "BackupWidgetDesktopAttachmentFailed",
                        error.Message),
                    LocalizationService.Instance["BackupWidgetTitle"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
        }

        _statusWidget.SetSize(_settings.BackupWidgetSize);
        var adjustedPosition = GetStatusWidgetPosition(
            _statusWidget.Left,
            _statusWidget.Top);
        _statusWidget.Left = adjustedPosition.X;
        _statusWidget.Top = adjustedPosition.Y;
        ApplyStatusWidgetTheme();
        _statusWidget.SetAlwaysOnTop(_settings.BackupWidgetAlwaysOnTop);
        _statusWidget.IsPositionLocked = _settings.BackupWidgetPositionLocked;
        _statusWidget.SetClickThrough(_settings.BackupWidgetClickThrough);
        if (!_statusWidget.IsVisible)
        {
            _statusWidget.Show();
        }
    }

    private void ApplyStatusWidgetTheme()
    {
        if (_statusWidget is not { } widget)
        {
            return;
        }

        var selectedTheme = _previewWidgetTheme ?? _settings.BackupWidgetTheme;
        var theme = GetEffectiveWidgetTheme(selectedTheme);
        var opacity = _previewWidgetOpacity ?? (
            selectedTheme is AppSettings.AppTheme or AppSettings.SystemTheme
                ? _settings.BackupWidgetAppSystemOpacity
                : _settings.BackupWidgetOpacity);
        if (selectedTheme is AppSettings.AppTheme or AppSettings.SystemTheme)
        {
            theme = ThemeService.IsDarkTheme(theme)
                ? AppSettings.TransparentDarkTheme
                : AppSettings.TransparentLightTheme;
        }

        widget.IsTransparentTheme = theme is
            AppSettings.TransparentTheme
            or AppSettings.TransparentDarkTheme
            or AppSettings.TransparentLightTheme;
        widget.IsLightTransparentTheme = theme == AppSettings.TransparentLightTheme;
        ThemeService.Apply(widget, theme, opacity);
    }

    private string GetEffectiveWidgetTheme() =>
        GetEffectiveWidgetTheme(_settings.BackupWidgetTheme);

    private string GetEffectiveWidgetTheme(string widgetTheme) =>
        widgetTheme == AppSettings.AppTheme
            ? _settings.Theme
            : widgetTheme;

    private void PreviewWidgetAppearance(string theme, int opacity)
    {
        _previewWidgetTheme = theme;
        _previewWidgetOpacity = opacity;
        if (_statusWidget is not null)
        {
            ApplyStatusWidgetTheme();
        }
    }

    private void ClearWidgetAppearancePreview()
    {
        _previewWidgetTheme = null;
        _previewWidgetOpacity = null;
        if (_statusWidget is not null)
        {
            _statusWidget.SetSize(_settings.BackupWidgetSize);
            var position = GetStatusWidgetPosition(
                _statusWidget.Left,
                _statusWidget.Top);
            _statusWidget.Left = position.X;
            _statusWidget.Top = position.Y;
            ApplyStatusWidgetTheme();
        }
    }

    private void PreviewWidgetSize(string size)
    {
        if (_statusWidget is not { } widget)
        {
            return;
        }

        widget.SetSize(size);
        var position = GetStatusWidgetPosition(widget.Left, widget.Top, size);
        widget.Left = position.X;
        widget.Top = position.Y;
    }

    private System.Windows.Point GetStatusWidgetPosition(
        double? savedLeft,
        double? savedTop,
        string? widgetSize = null)
    {
        const double margin = 18;
        var size = widgetSize ?? _settings.BackupWidgetSize;
        var widgetWidth = BackupStatusWidget.GetWidthForSize(size);
        var widgetHeight = BackupStatusWidget.GetHeightForSize(size);
        var screens = Forms.Screen.AllScreens;
        var savedPointIsValid = savedLeft is { } left
            && savedTop is { } top
            && double.IsFinite(left)
            && double.IsFinite(top)
            && left >= int.MinValue
            && left <= int.MaxValue
            && top >= int.MinValue
            && top <= int.MaxValue;
        var savedScreen = savedPointIsValid
            ? screens.FirstOrDefault(screen => screen.WorkingArea.Contains(
                (int)savedLeft!.Value,
                (int)savedTop!.Value))
            : null;
        var screen = savedScreen ?? Forms.Screen.PrimaryScreen;
        if (screen is null)
        {
            var workArea = SystemParameters.WorkArea;
            return new System.Windows.Point(
                workArea.Right - widgetWidth - margin,
                workArea.Bottom - widgetHeight - margin);
        }

        var area = screen.WorkingArea;
        var maxLeft = Math.Max(area.Left, area.Right - widgetWidth - margin);
        var maxTop = Math.Max(area.Top, area.Bottom - widgetHeight - margin);
        return savedScreen is null
            ? new System.Windows.Point(maxLeft, maxTop)
            : new System.Windows.Point(
                Math.Clamp(savedLeft!.Value, area.Left, maxLeft),
                Math.Clamp(savedTop!.Value, area.Top, maxTop));
    }

    private void StatusWidget_PositionChanged(object? sender, EventArgs e)
    {
        if (sender is not BackupStatusWidget widget)
        {
            return;
        }

        _statusWidgetPositionSaveTimer.Stop();
        if (!_settings.BackupWidgetUseSpecificStartPosition)
        {
            _settings.BackupWidgetLeft = widget.Left;
            _settings.BackupWidgetTop = widget.Top;
            SaveSettings();
        }
    }

    private void StatusWidget_OptionsChanged(object? sender, EventArgs e)
    {
        if (sender is not BackupStatusWidget widget)
        {
            return;
        }

        var previousClickThrough = _settings.BackupWidgetClickThrough;
        var previousAlwaysOnTop = _settings.BackupWidgetAlwaysOnTop;
        var previousPositionLocked = _settings.BackupWidgetPositionLocked;
        _settings.BackupWidgetClickThrough = widget.IsClickThrough;
        _settings.BackupWidgetAlwaysOnTop = widget.IsAlwaysOnTop;
        _settings.BackupWidgetPositionLocked = widget.IsPositionLocked;
        if (SaveSettings())
        {
            return;
        }

        _settings.BackupWidgetClickThrough = previousClickThrough;
        _settings.BackupWidgetAlwaysOnTop = previousAlwaysOnTop;
        _settings.BackupWidgetPositionLocked = previousPositionLocked;
        widget.SetClickThrough(previousClickThrough);
        widget.SetAlwaysOnTop(previousAlwaysOnTop);
        widget.IsPositionLocked = previousPositionLocked;
    }

    private void StatusWidget_LocationChanged(object? sender, EventArgs e)
    {
        if (sender is not BackupStatusWidget widget)
        {
            return;
        }

        if (_settings.BackupWidgetUseSpecificStartPosition)
        {
            return;
        }

        _settings.BackupWidgetLeft = widget.Left;
        _settings.BackupWidgetTop = widget.Top;
        _statusWidgetPositionSaveTimer.Stop();
        _statusWidgetPositionSaveTimer.Start();
    }

    private void StatusWidgetPositionSaveTimer_Tick(object? sender, EventArgs e)
    {
        _statusWidgetPositionSaveTimer.Stop();
        SaveSettings();
    }

    private void UpdateStatusWidget()
    {
        if (!_settings.BackupWidgetEnabled || _statusWidget is null)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var statuses = new List<BackupWidgetJobStatus>();
        var queuedJobOrder = _activeBackupJobIds.Count == 0
            ? new Dictionary<string, int>(StringComparer.Ordinal)
            : _jobs
                .Where(job =>
                    !_activeBackupJobIds.Contains(job.Id)
                    && GetNextBackupTime(job) is { } nextRun
                    && nextRun <= now)
                .Select((job, index) => new { job.Id, Index = index + 1 })
                .ToDictionary(item => item.Id, item => item.Index, StringComparer.Ordinal);
        var scheduledJobs = _jobs
            .Select(job => (Job: job, NextRun: GetNextBackupTime(job)))
            .Where(item => item.NextRun is not null)
            .OrderBy(item => _activeBackupJobIds.Contains(item.Job.Id)
                ? 0
                : queuedJobOrder.ContainsKey(item.Job.Id) ? 1 : 2)
            .ThenBy(item => queuedJobOrder.TryGetValue(item.Job.Id, out var queuePosition)
                ? queuePosition
                : int.MaxValue)
            .ThenBy(item => item.NextRun);
        foreach (var scheduledJob in scheduledJobs)
        {
            var job = scheduledJob.Job;
            var nextRun = scheduledJob.NextRun!.Value;
            var isActive = _activeBackupJobIds.Contains(job.Id);
            var remaining = nextRun - now;
            if (remaining < TimeSpan.Zero)
            {
                remaining = TimeSpan.Zero;
            }

            if (isActive)
            {
                var progress = _lastWidgetProgress;
                var hasProgress = progress is { TotalBytes: > 0 };
                var progressValue = hasProgress
                    ? Math.Clamp(progress!.BytesProcessed * 100d / progress.TotalBytes, 0, 100)
                    : 0;
                var status = hasProgress
                    ? LocalizationService.Instance.Format(
                        "BackupWidgetProgressStatus",
                        progressValue.ToString("0", CultureInfo.CurrentCulture))
                    : LocalizationService.Instance["PreparingBackup"];
                statuses.Add(new BackupWidgetJobStatus(
                    job.Name,
                    status,
                    progressValue,
                    IsIndeterminate: !hasProgress,
                    CurrentFile: progress?.CurrentFile,
                    IsActive: true,
                    CanCancel: _activeBackupCancellation is not null
                        && !_backupCancellationRequested,
                    IsCancelling: _backupCancellationRequested,
                    IsClickThrough: _settings.BackupWidgetClickThrough));
                continue;
            }

            if (queuedJobOrder.TryGetValue(job.Id, out var queuePosition))
            {
                var status = queuePosition == 1
                    ? LocalizationService.Instance["BackupWidgetWaitingNext"]
                    : LocalizationService.Instance.Format(
                        "BackupWidgetQueuedLater",
                        queuePosition.ToString(CultureInfo.CurrentCulture));
                statuses.Add(new BackupWidgetJobStatus(
                    job.Name,
                    status,
                    ProgressValue: 0,
                    IsIndeterminate: false,
                    CurrentFile: null,
                    IsActive: false,
                    CanCancel: false,
                    IsCancelling: false,
                    IsClickThrough: _settings.BackupWidgetClickThrough));
                continue;
            }

            var interval = job.Schedule.Interval;
            var elapsed = interval > TimeSpan.Zero
                ? TimeSpan.FromSeconds(Math.Clamp(
                    interval.TotalSeconds - remaining.TotalSeconds,
                    0,
                    interval.TotalSeconds))
                : TimeSpan.Zero;
            var progressValueForCountdown = interval > TimeSpan.Zero
                ? elapsed.TotalSeconds * 100d / interval.TotalSeconds
                : 100;
            statuses.Add(new BackupWidgetJobStatus(
                job.Name,
                LocalizationService.Instance.Format(
                    "BackupWidgetWaitingStatus",
                    FormatWidgetDuration(remaining)),
                progressValueForCountdown,
                IsIndeterminate: false,
                CurrentFile: null,
                IsActive: false,
                CanCancel: false,
                IsCancelling: false,
                IsClickThrough: _settings.BackupWidgetClickThrough));
        }

        _statusWidget.ShowJobs(statuses);
    }

    private static string FormatWidgetDuration(TimeSpan duration)
    {
        var days = (int)duration.TotalDays;
        return days > 0
            ? $"{days}d {duration.Hours:00}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}";
    }

    private static string DescribeSchedule(BackupSchedule schedule) =>
        schedule.Enabled
            ? $"Every {schedule.Days} days, {schedule.Hours} hours, {schedule.Minutes} minutes"
            : "Disabled";

    private static string FormatCreatedAt(string createdAt) =>
        DateTimeOffset.TryParse(
            createdAt,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out var parsed)
            ? parsed.ToLocalTime().ToString("MMM d, yyyy 'at' h:mm tt", CultureInfo.CurrentCulture)
            : createdAt;

    private static string FormatLastRun(string? lastRun)
    {
        if (string.IsNullOrWhiteSpace(lastRun))
        {
            return LocalizationService.Instance["Never"];
        }

        return DateTimeOffset.TryParse(
            lastRun,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out var parsed)
            ? parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : lastRun;
    }

    private void LogsToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.LogsVisible)
        {
            _settings.LogsWidth = (int)Math.Round(
                Math.Max(MinimumLogsWidth, LogsColumn.ActualWidth));
        }

        _settings.LogsVisible = !_settings.LogsVisible;
        ApplyLogsVisibility();
        SaveSettings();
    }

    private void ApplyLogsVisibility()
    {
        if (_settings.LogsVisible)
        {
            LogsColumn.MinWidth = MinimumLogsWidth;
            LogsColumn.Width = new GridLength(Math.Max(MinimumLogsWidth, _settings.LogsWidth));
            SplitterColumn.Width = new GridLength(6);
            LogsPanel.Visibility = Visibility.Visible;
            LogSplitter.Visibility = Visibility.Visible;
            LogsToggleButton.Content = LocalizationService.Instance["HideLogs"];
        }
        else
        {
            LogsColumn.MinWidth = 0;
            LogsColumn.Width = new GridLength(0);
            SplitterColumn.Width = new GridLength(0);
            LogsPanel.Visibility = Visibility.Collapsed;
            LogSplitter.Visibility = Visibility.Collapsed;
            LogsToggleButton.Content = LocalizationService.Instance["ShowLogs"];
        }
    }

    private void OpenSourceLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(
                this,
                $"Could not open the source repository: {error.Message}",
                "Open source repository",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(
            _settings,
            TryApplySettings,
            GetWidgetPosition,
            ResetWidgetPosition,
            PreviewWidgetAppearance,
            PreviewWidgetSize)
        {
            Owner = this,
        };
        dialog.ShowDialog();
        ClearWidgetAppearancePreview();
    }

    private System.Windows.Point GetWidgetPosition() =>
        _statusWidget is { IsVisible: true } widget
            ? new System.Windows.Point(widget.Left, widget.Top)
            : GetStatusWidgetPosition(_settings.BackupWidgetLeft, _settings.BackupWidgetTop);

    private System.Windows.Point ResetWidgetPosition()
    {
        var area = Forms.Screen.PrimaryScreen?.WorkingArea;
        var position = area is { } workingArea
            ? new System.Windows.Point(workingArea.Left, workingArea.Top)
            : new System.Windows.Point(
                SystemParameters.WorkArea.Left,
                SystemParameters.WorkArea.Top);
        if (_statusWidget is { } widget)
        {
            widget.Left = position.X;
            widget.Top = position.Y;
        }

        return position;
    }

    private bool TryApplySettings(AppSettings updatedSettings)
    {
        var previousSettings = _settings;
        var startupSettingChanged =
            updatedSettings.StartWithWindows != previousSettings.StartWithWindows;
        if (startupSettingChanged)
        {
            try
            {
                SetWindowsStartupRegistration(updatedSettings.StartWithWindows);
            }
            catch (Exception error) when (
                error is IOException
                    or UnauthorizedAccessException
                    or System.Security.SecurityException
                    or PlatformNotSupportedException)
            {
                MessageBox.Show(
                    this,
                    $"Could not update the Windows startup setting: {error.Message}",
                    "Startup setting error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
            }
        }

        if (!updatedSettings.BackupWidgetUseSpecificStartPosition
            && _statusWidget is { IsVisible: true } widget)
        {
            updatedSettings.BackupWidgetLeft = widget.Left;
            updatedSettings.BackupWidgetTop = widget.Top;
        }

        _settings = updatedSettings;
        if (!SaveSettings())
        {
            _settings = previousSettings;
            if (startupSettingChanged)
            {
                try
                {
                    SetWindowsStartupRegistration(previousSettings.StartWithWindows);
                }
                catch (Exception error) when (
                    error is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
                        or PlatformNotSupportedException)
                {
                    MessageBox.Show(
                        this,
                        $"Could not restore the previous Windows startup setting: {error.Message}",
                        "Startup setting error",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }

            return false;
        }

        ThemeService.Apply(System.Windows.Application.Current, _settings.Theme);
        SyncHeaderLogo();
        LocalizationService.Instance.SetLanguage(_settings.Language);
        RefreshLocalizedText();
        ApplyLogsVisibility();
        if (_settings.BackupWidgetEnabled
            && _settings.BackupWidgetUseSpecificStartPosition
            && _statusWidget is { IsVisible: true } statusWidget)
        {
            var position = GetStatusWidgetPosition(
                _settings.BackupWidgetLeft,
                _settings.BackupWidgetTop);
            statusWidget.Left = position.X;
            statusWidget.Top = position.Y;
        }

        UpdateStatusWidgetVisibility();
        UpdateStatusWidget();
        return true;
    }

    private void RefreshLocalizedText()
    {
        _trayIcon.Text = LocalizationService.Instance["AppTitle"];
        _trayOpenMenuItem.Text = LocalizationService.Instance["TrayOpen"];
        _trayExitMenuItem.Text = LocalizationService.Instance["TrayExit"];
        if (_currentJob is { } job)
        {
            PageSubtitle.Text = LocalizationService.Instance.Format(
                "CreatedAt",
                FormatCreatedAt(job.CreatedAt));
            SourceLabel.Text = LocalizationService.Instance[
                job.SourceIsFile ? "SourceFileLabel" : "SourceFolderLabel"];
        }

        LogScopeText.Text = _currentJob is not null
            ? LocalizationService.Instance.Format("LogsThisJob", _currentJob.Name)
            : LocalizationService.Instance["LogsAllJobs"];
        UpdateNextBackupCountdown();
        RefreshLogs();
    }

    private static void SetWindowsStartupRegistration(bool enabled)
    {
        using var runKey = Registry.CurrentUser.CreateSubKey(WindowsRunKeyPath, writable: true)
            ?? throw new IOException("Could not access the current user's Windows startup settings.");

        if (!enabled)
        {
            runKey.DeleteValue(WindowsRunValueName, throwOnMissingValue: false);
            return;
        }

        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new IOException("Could not determine the app's executable path.");
        }

        runKey.SetValue(
            WindowsRunValueName,
            $"\"{executablePath}\"",
            RegistryValueKind.String);
    }

    private bool SaveSettings()
    {
        try
        {
            _settingsService.Save(_settings);
            return true;
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(
                this,
                $"Could not save settings: {error.Message}",
                "Settings error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyLogsVisibility();
        if (!_interruptedBackupsChecked)
        {
            _interruptedBackupsChecked = true;
            var cleanupWarnings = _dataService.CleanupInterruptedBackups(_jobs);
            if (cleanupWarnings.Count > 0)
            {
                MessageBox.Show(
                    this,
                    "Some unfinished backup files could not be removed:"
                        + $"{Environment.NewLine}{string.Join(Environment.NewLine, cleanupWarnings)}",
                    "Interrupted backup cleanup",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        if (_settings.MinimizeOnLaunch)
        {
            WindowState = System.Windows.WindowState.Minimized;
        }
    }

    private sealed class LogRow(JobLogEntry entry, string message)
    {
        public string DisplayTime => entry.DisplayTime;

        public string DisplayMessage => message;

        public DateTimeOffset SortTime =>
            DateTimeOffset.TryParse(
                entry.Timestamp,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out var parsed)
                ? parsed
                : DateTimeOffset.MinValue;
    }
}
