using System.ComponentModel;
using System.Globalization;
using System.Windows;
using SimpleAutoBackup.Services;

namespace SimpleAutoBackup.Views;

public partial class BackupProgressWindow : Window
{
    private bool _canClose;
    private bool _cancelRequested;

    public BackupProgressWindow(string jobName)
    {
        InitializeComponent();
        JobNameText.Text = string.Format(
            CultureInfo.CurrentCulture,
            LocalizationService.Instance["CreatingBackupFor"],
            jobName);
    }

    public event EventHandler? CancelRequested;

    public void UpdateProgress(BackupProgress progress)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => UpdateProgress(progress));
            return;
        }

        if (!IsVisible)
        {
            return;
        }

        if (progress.TotalBytes <= 0)
        {
            BackupProgressBar.IsIndeterminate = true;
            ProgressText.Text = LocalizationService.Instance["PreparingBackup"];
        }
        else
        {
            BackupProgressBar.IsIndeterminate = false;
            var percent = Math.Clamp(
                progress.BytesProcessed * 100d / progress.TotalBytes,
                0,
                100);
            BackupProgressBar.Value = percent;
            ProgressText.Text =
                $"{FormatBytes(progress.BytesProcessed)} of {FormatBytes(progress.TotalBytes)}  ·  "
                + $"{percent.ToString("0.0", CultureInfo.InvariantCulture)}%";
        }

        CurrentFileText.Text = progress.CurrentFile;
    }

    public void CloseAfterBackup()
    {
        _canClose = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        RequestCancel();
    }

    private void RequestCancel()
    {
        if (_cancelRequested)
        {
            return;
        }

        _cancelRequested = true;
        CancelButton.Content = LocalizationService.Instance["CancellingBackup"];
        CancelButton.IsEnabled = false;
        ProgressText.Text = LocalizationService.Instance["RemovingIncompleteArchive"];
        CancelRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_canClose)
        {
            e.Cancel = true;
            RequestCancel();
        }
    }

    private static string FormatBytes(long bytes)
    {
        var size = (double)bytes;
        var units = new[] { "B", "KB", "MB", "GB", "TB" };
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return $"{size.ToString(unit == 0 ? "0" : "0.0", CultureInfo.InvariantCulture)} {units[unit]}";
    }
}
