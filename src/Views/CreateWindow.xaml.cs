using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SimpleAutoBackup.Models;
using SimpleAutoBackup.Services;
using Button = System.Windows.Controls.Button;
using MessageBox = SimpleAutoBackup.Views.AppDialog;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;
using TextBox = System.Windows.Controls.TextBox;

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
        var useSevenZip = defaultArchiveFormat == BackupJob.SevenZipArchiveFormat;
        SevenZipArchiveRadioButton.IsChecked = useSevenZip;
        ZipArchiveRadioButton.IsChecked = !useSevenZip;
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
        DestinationTextBox.Text = job.Destination;
        ProtectArchiveCheckBox.Visibility = Visibility.Collapsed;
        SubmitButton.Content = LocalizationService.Instance["SaveJob"];
        foreach (var destination in job.AdditionalDestinations)
        {
            AddAdditionalDestinationRow(destination);
        }

        SourceTextBox.Focus();
    }

    public string JobName => NameTextBox.Text.Trim();

    public string SourcePath => SourceTextBox.Text.Trim();

    public bool SourceIsFile => FileSourceRadioButton.IsChecked == true;

    public string ArchiveFormat =>
        SevenZipArchiveRadioButton.IsChecked == true
            ? BackupJob.SevenZipArchiveFormat
            : BackupJob.ZipArchiveFormat;

    public string DestinationFolder => DestinationTextBox.Text.Trim();

    public IReadOnlyList<string> AdditionalDestinationFolders =>
        _additionalDestinationTextBoxes.Select(textBox => textBox.Text.Trim()).ToArray();

    public string? ArchivePassword
    {
        get
        {
            if (ProtectArchiveCheckBox.IsChecked != true)
            {
                return null;
            }

            var password = ArchivePasswordBox.Password;
            if (string.IsNullOrEmpty(password)
                && ArchivePasswordConfirmBox.Password.Length == 0)
            {
                return null;
            }

            return password;
        }
    }

    private readonly List<TextBox> _additionalDestinationTextBoxes = [];

    private void ProtectArchiveChanged(object sender, RoutedEventArgs e)
    {
        var visible = ProtectArchiveCheckBox.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
        ArchivePasswordLabel.Visibility = visible;
        ArchivePasswordBox.Visibility = visible;
        ArchivePasswordConfirmLabel.Visibility = visible;
        ArchivePasswordConfirmBox.Visibility = visible;
        ArchivePasswordNote.Visibility = visible;
    }

    private void SourceType_Checked(object sender, RoutedEventArgs e)
    {
        SourceLabel.Text = LocalizationService.Instance[
            SourceIsFile ? "SourceFile" : "SourceFolder"];
    }

    private void AddDestination_Click(object sender, RoutedEventArgs e)
    {
        AddAdditionalDestinationRow("");
        _additionalDestinationTextBoxes[^1].Focus();
    }

    private void AddAdditionalDestinationRow(string destination)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textBox = new TextBox
        {
            Text = destination,
            Margin = new Thickness(0, 0, 6, 0),
        };
        var browseButton = new Button
        {
            Content = LocalizationService.Instance["Browse"],
            Style = (Style)FindResource("ActionButtonStyle"),
        };
        browseButton.Click += (_, _) =>
            BrowseFolder(textBox, LocalizationService.Instance["ChooseBackupLocation"]);

        var removeButton = new Button
        {
            Content = LocalizationService.Instance["RemoveBackupLocationButton"],
            ToolTip = LocalizationService.Instance["RemoveBackupLocation"],
            Style = (Style)FindResource("ActionButtonStyle"),
            Margin = new Thickness(0, 0, 6, 0),
        };
        removeButton.Click += (_, _) =>
        {
            AdditionalDestinationRows.Children.Remove(row);
            _additionalDestinationTextBoxes.Remove(textBox);
        };

        Grid.SetColumn(removeButton, 1);
        Grid.SetColumn(browseButton, 2);
        row.Children.Add(textBox);
        row.Children.Add(removeButton);
        row.Children.Add(browseButton);
        AdditionalDestinationRows.Children.Add(row);
        _additionalDestinationTextBoxes.Add(textBox);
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

        if (ProtectArchiveCheckBox.IsChecked == true)
        {
            var password = ArchivePasswordBox.Password;
            var confirmation = ArchivePasswordConfirmBox.Password;
            if (string.IsNullOrWhiteSpace(password))
            {
                MessageBox.Show(
                    this,
                    LocalizationService.Instance["ArchivePasswordRequired"],
                    LocalizationService.Instance["PasswordProtection"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                ArchivePasswordBox.Focus();
                return;
            }

            if (!string.Equals(password, confirmation, StringComparison.Ordinal))
            {
                MessageBox.Show(
                    this,
                    LocalizationService.Instance["ArchivePasswordMismatch"],
                    LocalizationService.Instance["PasswordProtection"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                ArchivePasswordConfirmBox.Focus();
                return;
            }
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

        var destinationFields = new List<TextBox> { DestinationTextBox };
        destinationFields.AddRange(_additionalDestinationTextBoxes);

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

        var uniqueDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var destinationField in destinationFields)
        {
            if (!PathValidation.TryGetFullPath(destinationField.Text.Trim(), out var destinationPath))
            {
                MessageBox.Show(
                    this,
                    LocalizationService.Instance["InvalidDestinationPath"],
                    LocalizationService.Instance["InvalidDestinationTitle"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                destinationField.Focus();
                destinationField.SelectAll();
                return;
            }

            destinationPath = Path.TrimEndingDirectorySeparator(destinationPath);
            if (!uniqueDestinations.Add(destinationPath))
            {
                MessageBox.Show(
                    this,
                    LocalizationService.Instance["DuplicateBackupLocations"],
                    LocalizationService.Instance["InvalidDestinationTitle"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                destinationField.Focus();
                destinationField.SelectAll();
                return;
            }

            if (!SourceIsFile && IsInsideDirectory(sourcePath, destinationPath))
            {
                MessageBox.Show(
                    this,
                    LocalizationService.Instance["DestinationInsideSource"],
                    LocalizationService.Instance["InvalidDestinationTitle"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                destinationField.Focus();
                destinationField.SelectAll();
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
                destinationField.Focus();
                destinationField.SelectAll();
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
                    destinationField.Focus();
                    return;
                }
            }

        }

        DialogResult = true;
    }

    private static bool IsInsideDirectory(string directory, string path)
    {
        var relativePath = Path.GetRelativePath(directory, path);
        return relativePath == "."
            || (!Path.IsPathRooted(relativePath)
                && relativePath != ".."
                && !relativePath.StartsWith(
                    $"..{Path.DirectorySeparatorChar}",
                    StringComparison.Ordinal)
                && !relativePath.StartsWith(
                    $"..{Path.AltDirectorySeparatorChar}",
                    StringComparison.Ordinal));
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
