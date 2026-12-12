using System.Windows;
using SimpleAutoBackup.Services;
using MessageBox = SimpleAutoBackup.Views.AppDialog;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;

namespace SimpleAutoBackup.Views;

public partial class ChangePasswordWindow : Window
{
    public ChangePasswordWindow(bool passwordProtected)
    {
        InitializeComponent();
        RemovePasswordCheckBox.IsChecked = false;
        PasswordBox.IsEnabled = true;
        ConfirmPasswordBox.IsEnabled = true;
        RemovePasswordCheckBox.Visibility =
            passwordProtected ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool RemovePassword => RemovePasswordCheckBox.IsChecked == true;

    public string? NewPassword => RemovePassword ? null : PasswordBox.Password;

    private void RemovePasswordChanged(object sender, RoutedEventArgs e)
    {
        var removePassword = RemovePasswordCheckBox.IsChecked == true;
        PasswordLabel.IsEnabled = !removePassword;
        PasswordBox.IsEnabled = !removePassword;
        ConfirmPasswordLabel.IsEnabled = !removePassword;
        ConfirmPasswordBox.IsEnabled = !removePassword;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (RemovePassword)
        {
            DialogResult = true;
            return;
        }

        if (string.IsNullOrWhiteSpace(PasswordBox.Password))
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance["ArchivePasswordRequired"],
                LocalizationService.Instance["PasswordProtection"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            PasswordBox.Focus();
            return;
        }

        if (!string.Equals(
                PasswordBox.Password,
                ConfirmPasswordBox.Password,
                StringComparison.Ordinal))
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance["ArchivePasswordMismatch"],
                LocalizationService.Instance["PasswordProtection"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            ConfirmPasswordBox.Focus();
            return;
        }

        DialogResult = true;
    }
}
