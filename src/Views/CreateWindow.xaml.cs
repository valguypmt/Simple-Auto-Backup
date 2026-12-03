using System.Windows;
using Microsoft.Win32;
using SimpleAutoBackup.Models;
using MessageBox = SimpleAutoBackup.Views.AppDialog;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace SimpleAutoBackup.Views;

public partial class CreateJobWindow : Window
{
    public CreateJobWindow()
    {
        InitializeComponent();
        FolderSourceRadioButton.IsChecked = true;
        NameTextBox.Focus();
    }

    public CreateJobWindow(BackupJob job)
        : this()
    {
        Title = "Edit backup job";
        DialogHeading.Text = "Edit job name and locations";
        NameTextBox.Text = job.Name;
        SourceTextBox.Text = job.Source;
        FileSourceRadioButton.IsChecked = job.SourceIsFile;
        FolderSourceRadioButton.IsChecked = !job.SourceIsFile;
        DestinationTextBox.Text = job.Destination;
        SubmitButton.Content = "Save changes";
        SourceTextBox.Focus();
    }

    public string JobName => NameTextBox.Text.Trim();

    public string SourcePath => SourceTextBox.Text.Trim();

    public bool SourceIsFile => FileSourceRadioButton.IsChecked == true;

    public string DestinationFolder => DestinationTextBox.Text.Trim();

    private void SourceType_Checked(object sender, RoutedEventArgs e)
    {
        SourceLabel.Text = SourceIsFile ? "Source file" : "Source folder";
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        if (SourceIsFile)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose a source file",
                CheckFileExists = true,
                Multiselect = false,
            };
            if (dialog.ShowDialog(this) == true)
            {
                SourceTextBox.Text = dialog.FileName;
            }

            return;
        }

        BrowseFolder(SourceTextBox, "Choose a source folder");
    }

    private void BrowseDestination_Click(object sender, RoutedEventArgs e)
    {
        BrowseFolder(DestinationTextBox, "Choose a backup location");
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        if (JobName.Length < BackupJob.MinimumNameLength
            || JobName.Length > BackupJob.MaximumNameLength)
        {
            MessageBox.Show(
                this,
                $"Choose a job name between {BackupJob.MinimumNameLength} and "
                + $"{BackupJob.MaximumNameLength} characters long.",
                "Check job name",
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
                "Choose a source and backup location.",
                "Missing information",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var sourceExists = SourceIsFile ? File.Exists(SourcePath) : Directory.Exists(SourcePath);
        if (!sourceExists)
        {
            var sourceType = SourceIsFile ? "file" : "folder";
            MessageBox.Show(
                this,
                $"The source {sourceType} doesn't exist. Choose an existing {sourceType}.",
                $"Source {sourceType} not found",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            SourceTextBox.Focus();
            return;
        }

        if (!Directory.Exists(DestinationFolder))
        {
            var answer = MessageBox.Show(
                this,
                $"The backup location doesn't exist:{Environment.NewLine}{DestinationFolder}"
                    + $"{Environment.NewLine}{Environment.NewLine}Create it now?",
                "Create backup folder",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(DestinationFolder);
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
                    $"Could not create the backup folder: {error.Message}",
                    "Folder creation error",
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
