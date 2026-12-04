using System.Windows;
using Microsoft.Win32;
using SimpleAutoBackup.Models;
using SimpleAutoBackup.Services;
using MessageBox = SimpleAutoBackup.Views.AppDialog;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace SimpleAutoBackup.Views;

public partial class CreateJobWindow : Window
{
    public CreateJobWindow()
        : this(BackupJob.ZipArchiveFormat)
    {
    }

    public CreateJobWindow(string defaultArchiveFormat)
    {
        InitializeComponent();
        FolderSourceRadioButton.IsChecked = true;
        SevenZipArchiveFormatRadioButton.IsChecked =
            defaultArchiveFormat == BackupJob.SevenZipArchiveFormat;
        ZipArchiveFormatRadioButton.IsChecked =
            defaultArchiveFormat != BackupJob.SevenZipArchiveFormat;
        NameTextBox.Focus();
    }

    public CreateJobWindow(BackupJob job)
        : this(job.ArchiveFormat)
    {
        Title = LocalizationService.Instance["EditJobTitle"];
        DialogHeading.Text = LocalizationService.Instance["EditJobHeading"];
        NameTextBox.Text = job.Name;
        SourceTextBox.Text = job.Source;
        FileSourceRadioButton.IsChecked = job.SourceIsFile;
        FolderSourceRadioButton.IsChecked = !job.SourceIsFile;
        SevenZipArchiveFormatRadioButton.IsChecked =
            job.ArchiveFormat == BackupJob.SevenZipArchiveFormat;
        ZipArchiveFormatRadioButton.IsChecked =
            job.ArchiveFormat != BackupJob.SevenZipArchiveFormat;
        DestinationTextBox.Text = job.Destination;
        SubmitButton.Content = LocalizationService.Instance["SaveJob"];
        SourceTextBox.Focus();
    }

    public string JobName => NameTextBox.Text.Trim();

    public string SourcePath => SourceTextBox.Text.Trim();

    public bool SourceIsFile => FileSourceRadioButton.IsChecked == true;

    public string ArchiveFormat =>
        SevenZipArchiveFormatRadioButton.IsChecked == true
            ? BackupJob.SevenZipArchiveFormat
            : BackupJob.ZipArchiveFormat;

    public string DestinationFolder => DestinationTextBox.Text.Trim();

    private void SourceType_Checked(object sender, RoutedEventArgs e)
    {
        SourceLabel.Text = LocalizationService.Instance[
            SourceIsFile ? "SourceFile" : "SourceFolder"];
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        if (SourceIsFile)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = LocalizationService.Instance["ChooseSourceFile"],
                CheckFileExists = true,
                Multiselect = false,
            };
            if (dialog.ShowDialog(this) == true)
            {
                SourceTextBox.Text = dialog.FileName;
            }

            return;
        }

        BrowseFolder(SourceTextBox, LocalizationService.Instance["ChooseSourceFolder"]);
    }

    private void BrowseDestination_Click(object sender, RoutedEventArgs e)
    {
        BrowseFolder(DestinationTextBox, LocalizationService.Instance["ChooseBackupLocation"]);
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        if (JobName.Length < BackupJob.MinimumNameLength
            || JobName.Length > BackupJob.MaximumNameLength)
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance.Format(
                    "InvalidJobName",
                    BackupJob.MinimumNameLength,
                    BackupJob.MaximumNameLength),
                LocalizationService.Instance["CheckJobName"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            NameTextBox.Focus();
            NameTextBox.SelectAll();
            return;
        }

        if (string.IsNullOrWhiteSpace(SourcePath)
            || string.IsNullOrWhiteSpace(DestinationFolder))
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance["MissingJobInformation"],
                LocalizationService.Instance["MissingInformation"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!PathValidation.TryGetFullPath(SourcePath, out var sourcePath))
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance["InvalidSourcePath"],
                LocalizationService.Instance["InvalidSourcePathTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            SourceTextBox.Focus();
            SourceTextBox.SelectAll();
            return;
        }

        if (!PathValidation.TryGetFullPath(DestinationFolder, out var destinationPath))
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance["InvalidDestinationPath"],
                LocalizationService.Instance["InvalidDestinationTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            DestinationTextBox.Focus();
            DestinationTextBox.SelectAll();
            return;
        }

        var sourceExists = SourceIsFile ? File.Exists(sourcePath) : Directory.Exists(sourcePath);
        if (!sourceExists)
        {
            var sourceType = LocalizationService.Instance[SourceIsFile ? "File" : "Folder"].ToLowerInvariant();
            MessageBox.Show(
                this,
                LocalizationService.Instance.Format("SourceMissing", sourceType),
                LocalizationService.Instance.Format("SourceNotFound", sourceType),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            SourceTextBox.Focus();
            return;
        }

        if (File.Exists(destinationPath))
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance["DestinationIsFile"],
                LocalizationService.Instance["InvalidDestinationTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            DestinationTextBox.Focus();
            DestinationTextBox.SelectAll();
            return;
        }

        if (!Directory.Exists(destinationPath))
        {
            var answer = MessageBox.Show(
                this,
                LocalizationService.Instance.Format(
                    "DestinationMissing",
                    Environment.NewLine,
                    destinationPath),
                LocalizationService.Instance["CreateBackupFolder"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(destinationPath);
            }
            catch (Exception error) when (
                error is IOException
                    or UnauthorizedAccessException
                    or ArgumentException
                    or NotSupportedException
                    or System.Security.SecurityException)
            {
                MessageBox.Show(
                    this,
                    LocalizationService.Instance.Format("CreateFolderFailed", error.Message),
                    LocalizationService.Instance["FolderCreationError"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                DestinationTextBox.Focus();
                return;
            }
        }

        DialogResult = true;
    }

    private void BrowseFolder(System.Windows.Controls.TextBox textBox, string title)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) == true)
        {
            textBox.Text = dialog.FolderName;
        }
    }
}
