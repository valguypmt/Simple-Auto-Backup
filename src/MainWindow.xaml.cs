using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Navigation;
using System.Windows.Threading;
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
    private readonly HashSet<string> _activeBackupJobIds = new(StringComparer.Ordinal);
    private readonly System.Drawing.Icon _trayIconImage;
    private readonly Forms.NotifyIcon _trayIcon;
    private readonly Forms.ToolStripMenuItem _trayOpenMenuItem;
    private readonly Forms.ToolStripMenuItem _trayExitMenuItem;

    private AppSettings _settings;
    private CancellationTokenSource? _activeBackupCancellation;
    private List<BackupJob> _jobs = [];
    private BackupJob? _currentJob;
    private bool _checkingScheduledBackups;
    private bool _isHiddenToTray;
    private bool _allowExit;
    private bool _interruptedBackupsChecked;
    private volatile bool _systemEnding;

    public MainWindow()
    {
        InitializeComponent();
        _nextBackupTimer.Tick += ScheduleTimer_Tick;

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

        var executablePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not determine the app's executable path.");
        _trayIconImage = System.Drawing.Icon.ExtractAssociatedIcon(executablePath)
            ?? throw new InvalidOperationException("Could not load the app's tray icon.");
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _trayIconImage,
            Text = LocalizationService.Instance["AppTitle"],
            Visible = false,
        };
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
        SetJobArchiveFormatSelection(job.ArchiveFormat);
        JobNameTextBox.Text = job.Name;
        JobSourceTextBox.Text = job.Source;
        JobDestinationTextBox.Text = job.Destination;
        LastRunValue.Text = FormatLastRun(job.LastRun);

        DaysTextBox.Text = job.Schedule.Days.ToString("00", CultureInfo.InvariantCulture);
        HoursTextBox.Text = job.Schedule.Hours.ToString("00", CultureInfo.InvariantCulture);
        MinutesTextBox.Text = job.Schedule.Minutes.ToString("00", CultureInfo.InvariantCulture);
        BackupSlotsTextBox.Text = job.BackupSlots.ToString(CultureInfo.InvariantCulture);
        UpdateNextBackupCountdown();
        RefreshLogs();
    }

    private void SetJobArchiveFormatSelection(string archiveFormat)
    {
        JobSevenZipArchiveFormatRadioButton.IsChecked =
            archiveFormat == BackupJob.SevenZipArchiveFormat;
        JobZipArchiveFormatRadioButton.IsChecked =
            archiveFormat != BackupJob.SevenZipArchiveFormat;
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
            dialog.ArchiveFormat);
    }

    private bool SaveJobEdits(
        BackupJob job,
        string name,
        string source,
        string destination,
        bool sourceIsFile,
        string archiveFormat)
    {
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
                StringComparison.OrdinalIgnoreCase))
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
                archiveFormat);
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

    private void SaveJobChangesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is not { } job)
        {
            return;
        }

        var name = JobNameTextBox.Text.Trim();
        if (name.Length < BackupJob.MinimumNameLength
            || name.Length > BackupJob.MaximumNameLength)
        {
            MessageBox.Show(
                this,
                $"Choose a job name between {BackupJob.MinimumNameLength} and "
                    + $"{BackupJob.MaximumNameLength} characters long.",
                "Check job name",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            JobNameTextBox.Focus();
            JobNameTextBox.SelectAll();
            return;
        }

        if (!PathValidation.TryGetFullPath(JobSourceTextBox.Text.Trim(), out var sourcePath))
        {
            MessageBox.Show(
                this,
                "Enter a valid absolute path for the source file or folder.",
                "Invalid source path",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            JobSourceTextBox.Focus();
            JobSourceTextBox.SelectAll();
            return;
        }

        var sourceExists = job.SourceIsFile
            ? File.Exists(sourcePath)
            : Directory.Exists(sourcePath);
        if (!sourceExists)
        {
            var sourceType = SourceTypeName(job);
            MessageBox.Show(
                this,
                $"The source {sourceType} doesn't exist. Choose an existing {sourceType}.",
                $"Source {sourceType} not found",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            JobSourceTextBox.Focus();
            JobSourceTextBox.SelectAll();
            return;
        }

        if (!PathValidation.TryGetFullPath(
                JobDestinationTextBox.Text.Trim(),
                out var destinationPath))
        {
            MessageBox.Show(
                this,
                "Enter a valid absolute path for the backup location, such as C:\\Backups.",
                "Invalid backup location",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            JobDestinationTextBox.Focus();
            JobDestinationTextBox.SelectAll();
            return;
        }

        if (File.Exists(destinationPath))
        {
            MessageBox.Show(
                this,
                "The backup location points to a file. Choose a folder instead.",
                "Invalid backup location",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            JobDestinationTextBox.Focus();
            JobDestinationTextBox.SelectAll();
            return;
        }

        if (!Directory.Exists(destinationPath))
        {
            var answer = MessageBox.Show(
                this,
                $"The backup location doesn't exist:{Environment.NewLine}{destinationPath}"
                    + $"{Environment.NewLine}{Environment.NewLine}Create it now?",
                "Create backup folder",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
        }

        var archiveFormat = JobSevenZipArchiveFormatRadioButton.IsChecked == true
            ? BackupJob.SevenZipArchiveFormat
            : BackupJob.ZipArchiveFormat;
        if (SaveJobEdits(
                job,
                name,
                sourcePath,
                destinationPath,
                job.SourceIsFile,
                job.ArchiveFormat))
        {
            ShowJobDetails(job);
            SetJobArchiveFormatSelection(archiveFormat);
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
        SetJobArchiveFormatSelection(job.ArchiveFormat);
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
                archiveFormat: dialog.ArchiveFormat);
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

        var archiveFormat = JobSevenZipArchiveFormatRadioButton.IsChecked == true
            ? BackupJob.SevenZipArchiveFormat
            : BackupJob.ZipArchiveFormat;
        if (archiveFormat == job.ArchiveFormat)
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
            SetJobArchiveFormatSelection(oldArchiveFormat);
            MessageBox.Show(
                this,
                $"Could not save the archive format: {error.Message}",
                "Archive format error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        try
        {
            var displayFormat = archiveFormat == BackupJob.SevenZipArchiveFormat ? "7z" : "ZIP";
            _dataService.RecordLog(job.Id, $"Archive format changed to {displayFormat}.");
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
        _activeBackupCancellation?.Cancel();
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
        _trayIcon.Visible = false;
        _trayIcon.ContextMenuStrip?.Dispose();
        _trayIcon.Dispose();
        _trayIconImage.Dispose();
    }

    private void SystemEvents_UserPreferenceChanged(
        object? sender,
        UserPreferenceChangedEventArgs e)
    {
        if (_settings.Theme == AppSettings.SystemTheme)
        {
            Dispatcher.BeginInvoke(new Action(() =>
                ThemeService.Apply(System.Windows.Application.Current, _settings.Theme)));
        }
    }

    private async void CreateBackupNowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJob is { } job)
        {
            if (HasUnsavedJobChanges(job))
            {
                MessageBox.Show(
                    this,
                    "Save your job changes before creating a backup.",
                    "Unsaved changes",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            await RunBackupAsync(job, isScheduled: false);
        }
    }

    private bool HasUnsavedJobChanges(BackupJob job) =>
        !string.Equals(JobNameTextBox.Text.Trim(), job.Name, StringComparison.Ordinal)
        || !string.Equals(
            JobSourceTextBox.Text.Trim(),
            job.Source,
            StringComparison.OrdinalIgnoreCase)
        || !string.Equals(
            JobDestinationTextBox.Text.Trim(),
            job.Destination,
            StringComparison.OrdinalIgnoreCase)
        || !string.Equals(
            JobSevenZipArchiveFormatRadioButton.IsChecked == true
                ? BackupJob.SevenZipArchiveFormat
                : BackupJob.ZipArchiveFormat,
            job.ArchiveFormat,
            StringComparison.Ordinal);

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

            var archivePath = backupResult.ArchivePath;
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
                    $"{(isScheduled ? "Automatic" : "Manual")} backup completed: {Path.GetFileName(archivePath)}");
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
                var details = saveErrors.Count == 0
                    ? archivePath
                    : $"{archivePath}{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, saveErrors)}";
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
                    $"The scheduled backup was created at:{Environment.NewLine}{archivePath}"
                        + $"{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, saveErrors)}",
                    "Scheduled backup completed with warnings",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        finally
        {
            _activeBackupJobIds.Remove(job.Id);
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
        if (_systemEnding)
        {
            cancellationSource.Cancel();
        }

        var progressWindow = new BackupProgressWindow(job.Name)
        {
            Owner = this,
        };
        var progress = new Progress<BackupProgress>(progressWindow.UpdateProgress);
        progressWindow.CancelRequested += (_, _) => cancellationSource.Cancel();
        progressWindow.Show();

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
        finally
        {
            if (ReferenceEquals(_activeBackupCancellation, cancellationSource))
            {
                _activeBackupCancellation = null;
            }

            if (progressWindow.IsVisible)
            {
                progressWindow.CloseAfterBackup();
            }
        }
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
        if (_currentJob is not { } job)
        {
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
            && DateTimeOffset.TryParse(
                job.Schedule.NextRunAt,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var nextRun)
                ? nextRun
                : null;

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
        var dialog = new SettingsWindow(_settings, TryApplySettings) { Owner = this };
        dialog.ShowDialog();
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
        LocalizationService.Instance.SetLanguage(_settings.Language);
        RefreshLocalizedText();
        ApplyLogsVisibility();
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
