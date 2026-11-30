using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.ViewModels;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Sleek Windows 11 Quick-Settings-style flyout panel docked cleanly above the taskbar.
/// </summary>
public partial class TrayFlyoutWindow : Window
{
    private DateTimeOffset _lastDeactivated = DateTimeOffset.MinValue;

    public event EventHandler? OpenMainWindowRequested;
    public event EventHandler? OpenSettingsRequested;

    public TrayFlyoutWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        SizeChanged += (_, _) =>
        {
            if (IsVisible) PositionNearTaskbar();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        TaskbarNative.MakeToolWindow(hwnd);
    }

    public void Toggle()
    {
        if (IsVisible)
        {
            Hide();
            return;
        }

        // Prevent immediate reopen when the user clicked the tray icon to dismiss the open flyout
        if ((DateTimeOffset.UtcNow - _lastDeactivated).TotalMilliseconds < 240)
            return;

        ShowAnimated();
    }

    public void ShowAnimated()
    {
        PositionNearTaskbar();
        Opacity = 0;
        SlideTransform.Y = 14;
        Show();
        Activate();
        PositionNearTaskbar();

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slide = new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        BeginAnimation(OpacityProperty, fade);
        SlideTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slide);
    }

    private void PositionNearTaskbar()
    {
        var workArea = SystemParameters.WorkArea;
        double w = ActualWidth > 10 ? ActualWidth : Width;
        double h = ActualHeight > 10 ? ActualHeight : 280;

        Left = Math.Max(workArea.Left + 8, workArea.Right - w - 4);
        Top = Math.Max(workArea.Top + 8, workArea.Bottom - h - 4);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _lastDeactivated = DateTimeOffset.UtcNow;
        if (IsVisible) Hide();
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Hide();
    }

    private void OnOpenMainWindowClick(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenMainWindowRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();
}
