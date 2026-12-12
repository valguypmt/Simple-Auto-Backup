using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SimpleAutoBackup.Models;
using SimpleAutoBackup.Services;
using Button = System.Windows.Controls.Button;

namespace SimpleAutoBackup.Views;

public sealed record BackupWidgetJobStatus(
    string JobName,
    string Status,
    double ProgressValue,
    bool IsIndeterminate,
    string? CurrentFile,
    bool IsActive,
    bool CanCancel,
    bool IsCancelling,
    bool IsClickThrough)
{
    public Visibility CurrentFileVisibility =>
        string.IsNullOrEmpty(CurrentFile) ? Visibility.Collapsed : Visibility.Visible;

    public Visibility CancelButtonVisibility =>
        IsActive && !IsClickThrough ? Visibility.Visible : Visibility.Collapsed;

    public string CancelButtonText =>
        LocalizationService.Instance[IsCancelling ? "CancellingBackup" : "CancelBackup"];
}

public partial class BackupStatusWidget : Window
{
    private const double SmallWidth = 170;

    private bool _clickThrough;
    private bool _alwaysOnTop;
    private IDisposable? _desktopSwitchSubscription;
    private readonly DispatcherTimer _desktopSwitchRefreshTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(300),
    };

    public static readonly DependencyProperty IsTransparentThemeProperty =
        DependencyProperty.Register(
            nameof(IsTransparentTheme),
            typeof(bool),
            typeof(BackupStatusWidget),
            new PropertyMetadata(false));

    public static readonly DependencyProperty IsLightTransparentThemeProperty =
        DependencyProperty.Register(
            nameof(IsLightTransparentTheme),
            typeof(bool),
            typeof(BackupStatusWidget),
            new PropertyMetadata(false));

    public BackupStatusWidget()
    {
        InitializeComponent();
        SourceInitialized += Widget_SourceInitialized;
        Closed += Widget_Closed;
        _desktopSwitchRefreshTimer.Tick += (_, _) => RefreshTopmostAfterDesktopSwitch();
        ShowJobs([]);
    }

    public event EventHandler? PositionChanged;
    public event Action<object?, Exception>? DesktopAttachmentFailed;
    public event Action<object?, Exception>? ConfigurationFailed;
    public event EventHandler? OpenAppRequested;
    public event EventHandler? CancelRequested;
    public event EventHandler? OptionsChanged;

    public bool IsPositionLocked { get; set; }
    public bool IsClickThrough => _clickThrough;
    public bool IsAlwaysOnTop => _alwaysOnTop;

    public static double GetScaleForSize(string size) =>
        size switch
        {
            AppSettings.MediumWidgetSize => 1.25,
            AppSettings.LargeWidgetSize => 1.5,
            AppSettings.ExtremeWidgetSize => 2,
            _ => 1,
        };

    public static double GetWidthForSize(string size) =>
        SmallWidth * GetScaleForSize(size);

    public static double GetHeightForSize(string size) =>
        100 * GetScaleForSize(size);

    public void SetSize(string size)
    {
        var scale = GetScaleForSize(size);
        Width = SmallWidth * scale;
        WidgetScaleTransform.ScaleX = scale;
        WidgetScaleTransform.ScaleY = scale;
    }

    public void SetAlwaysOnTop(bool enabled)
    {
        _alwaysOnTop = enabled;
        Topmost = enabled;
        if (new WindowInteropHelper(this).Handle != IntPtr.Zero)
        {
            ApplyAlwaysOnTop();
        }
    }

    public bool IsTransparentTheme
    {
        get => (bool)GetValue(IsTransparentThemeProperty);
        set => SetValue(IsTransparentThemeProperty, value);
    }

    public bool IsLightTransparentTheme
    {
        get => (bool)GetValue(IsLightTransparentThemeProperty);
        set => SetValue(IsLightTransparentThemeProperty, value);
    }

    public void SetClickThrough(bool enabled)
    {
        _clickThrough = enabled;
        OpenAppButton.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        if (new WindowInteropHelper(this).Handle != IntPtr.Zero)
        {
            ApplyClickThrough();
        }
    }

    public void ShowJobs(IReadOnlyList<BackupWidgetJobStatus> jobs)
    {
        JobsItemsControl.ItemsSource = jobs;
        EmptyStateText.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenAppButton_Click(object sender, RoutedEventArgs e)
    {
        OpenAppRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CancelBackupButton_Click(object sender, RoutedEventArgs e)
    {
        CancelRequested?.Invoke(this, EventArgs.Empty);
    }

    private void WidgetContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        ClickThroughMenuItem.IsChecked = _clickThrough;
        AlwaysOnTopMenuItem.IsChecked = _alwaysOnTop;
        LockPositionMenuItem.IsChecked = IsPositionLocked;
    }

    private void ClickThroughMenuItem_Click(object sender, RoutedEventArgs e)
    {
        SetClickThrough(ClickThroughMenuItem.IsChecked);
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AlwaysOnTopMenuItem_Click(object sender, RoutedEventArgs e)
    {
        SetAlwaysOnTop(AlwaysOnTopMenuItem.IsChecked);
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LockPositionMenuItem_Click(object sender, RoutedEventArgs e)
    {
        IsPositionLocked = LockPositionMenuItem.IsChecked;
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Widget_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsPositionLocked || e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (IsInsideButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        DragMove();
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsInsideButton(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is Button)
            {
                return true;
            }

            element = System.Windows.Media.VisualTreeHelper.GetParent(element);
        }

        return false;
    }

    private void Widget_SourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            DesktopWidgetHost.AttachToDesktop(this);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            DesktopAttachmentFailed?.Invoke(this, error);
        }

        try
        {
            _desktopSwitchSubscription = DesktopWidgetHost.WatchVirtualDesktopSwitch(
                OnVirtualDesktopSwitch);
        }
        catch (Win32Exception error)
        {
            ConfigurationFailed?.Invoke(this, error);
        }

        ApplyClickThrough();
        ApplyAlwaysOnTop();
    }

    private void OnVirtualDesktopSwitch()
    {
        if (!_alwaysOnTop || !IsVisible)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                _desktopSwitchRefreshTimer.Stop();
                _desktopSwitchRefreshTimer.Start();
            }));
    }

    private void RefreshTopmostAfterDesktopSwitch()
    {
        _desktopSwitchRefreshTimer.Stop();
        if (!_alwaysOnTop || !IsVisible)
        {
            return;
        }

        try
        {
            DesktopWidgetHost.MoveToCurrentVirtualDesktop(this);
            DesktopWidgetHost.SetTopmost(this, enabled: true);
        }
        catch (Exception error) when (
            error is Win32Exception or InvalidOperationException or COMException)
        {
            ConfigurationFailed?.Invoke(this, error);
        }
    }

    private void ApplyClickThrough()
    {
        try
        {
            DesktopWidgetHost.SetClickThrough(this, _clickThrough);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            ConfigurationFailed?.Invoke(this, error);
        }
    }

    private void ApplyAlwaysOnTop()
    {
        try
        {
            DesktopWidgetHost.SetTopmost(this, _alwaysOnTop);
        }
        catch (Exception error) when (
            error is Win32Exception or InvalidOperationException)
        {
            ConfigurationFailed?.Invoke(this, error);
        }
    }

    private void Widget_Closed(object? sender, EventArgs e)
    {
        _desktopSwitchRefreshTimer.Stop();
        if (_desktopSwitchSubscription is not { } subscription)
        {
            return;
        }

        try
        {
            subscription.Dispose();
        }
        catch (Win32Exception error)
        {
            ConfigurationFailed?.Invoke(this, error);
        }
    }
}
