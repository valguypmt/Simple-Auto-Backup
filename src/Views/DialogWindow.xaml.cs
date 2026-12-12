using System.Windows;
using System.Windows.Media;
using SimpleAutoBackup.Services;

namespace SimpleAutoBackup.Views;

public partial class AppDialogWindow : Window
{
    private readonly MessageBoxButton _buttons;
    private readonly bool _isMissingSourceDialog;

    public AppDialogWindow(
        string title,
        string message,
        MessageBoxButton buttons,
        MessageBoxImage image)
    {
        InitializeComponent();
        _buttons = buttons;
        title = LocalizationService.Instance.TranslateText(title);
        message = LocalizationService.Instance.TranslateText(message);
        Title = title;
        DialogTitleText.Text = title;
        DialogMessageText.Text = message;

        SetIcon(image);
        if (buttons == MessageBoxButton.YesNo)
        {
            SetActionButtonOrder(PrimaryButton, SecondaryButton, DeleteButton);
            Result = MessageBoxResult.No;
            SecondaryButton.Content = LocalizationService.Instance["No"];
            SecondaryButton.IsDefault = true;
            SecondaryButton.IsCancel = true;
            PrimaryButton.Content = LocalizationService.Instance["Yes"];
        }
        else if (buttons == MessageBoxButton.OK)
        {
            Result = MessageBoxResult.OK;
            SecondaryButton.Visibility = Visibility.Collapsed;
            PrimaryButton.IsDefault = true;
            PrimaryButton.IsCancel = true;
        }
        else
        {
            throw new NotSupportedException($"Dialog buttons '{buttons}' are not supported.");
        }
    }

    public AppDialogWindow(string title, string message, MessageBoxImage image)
    {
        InitializeComponent();
        _buttons = MessageBoxButton.OK;
        _isMissingSourceDialog = true;
        title = LocalizationService.Instance.TranslateText(title);
        message = LocalizationService.Instance.TranslateText(message);
        Title = title;
        DialogTitleText.Text = title;
        DialogMessageText.Text = message;
        SetIcon(image);

        DeleteButton.Visibility = Visibility.Visible;
        SecondaryButton.Content = LocalizationService.Instance["ButtonCancel"];
        SecondaryButton.IsCancel = true;
        PrimaryButton.Content = LocalizationService.Instance["EditSource"];
        PrimaryButton.IsDefault = true;
    }

    public MessageBoxResult Result { get; private set; }

    public MissingSourceChoice SourceChoice { get; private set; } = MissingSourceChoice.Cancel;

    private void SetActionButtonOrder(params System.Windows.Controls.Button[] buttons)
    {
        ActionButtonsPanel.Children.Clear();
        foreach (var button in buttons)
        {
            ActionButtonsPanel.Children.Add(button);
        }
    }

    private void SetIcon(MessageBoxImage image)
    {
        var (glyph, background, foreground) = image switch
        {
            MessageBoxImage.Error => ("!", "#FCE8E6", "#B3261E"),
            MessageBoxImage.Warning => ("!", "#FFF2D8", "#8A5A00"),
            MessageBoxImage.Question => ("?", "#ECEFF3", "#28313D"),
            _ => ("i", "#E8F0FE", "#2457A6"),
        };

        IconGlyph.Text = glyph;
        IconBadge.Background = Brush(background);
        IconGlyph.Foreground = Brush(foreground);
    }

    private static SolidColorBrush Brush(string color) =>
        new((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color));

    private void PrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isMissingSourceDialog)
        {
            SourceChoice = MissingSourceChoice.Edit;
            DialogResult = true;
            return;
        }

        Result = _buttons == MessageBoxButton.YesNo
            ? MessageBoxResult.Yes
            : MessageBoxResult.OK;
        DialogResult = true;
    }

    private void SecondaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isMissingSourceDialog)
        {
            SourceChoice = MissingSourceChoice.Cancel;
            DialogResult = false;
            return;
        }

        Result = MessageBoxResult.No;
        DialogResult = false;
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        SourceChoice = MissingSourceChoice.Delete;
        DialogResult = true;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isMissingSourceDialog)
        {
            SourceChoice = MissingSourceChoice.Cancel;
            DialogResult = false;
            return;
        }

        Result = _buttons == MessageBoxButton.YesNo
            ? MessageBoxResult.No
            : MessageBoxResult.OK;
        DialogResult = _buttons != MessageBoxButton.YesNo;
    }
}
