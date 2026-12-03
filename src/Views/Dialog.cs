using System.Windows;

namespace SimpleAutoBackup.Views;

public enum MissingSourceChoice
{
    Edit,
    Delete,
    Cancel,
}

public static class AppDialog
{
    public static MessageBoxResult Show(
        Window owner,
        string message,
        string caption,
        MessageBoxButton buttons,
        MessageBoxImage image)
    {
        var dialog = new AppDialogWindow(caption, message, buttons, image)
        {
            Owner = owner,
        };
        dialog.ShowDialog();
        return dialog.Result;
    }

    public static MissingSourceChoice ShowMissingSource(
        Window owner,
        string message,
        string caption)
    {
        var dialog = new AppDialogWindow(caption, message, MessageBoxImage.Warning)
        {
            Owner = owner,
        };
        dialog.ShowDialog();
        return dialog.SourceChoice;
    }
}
