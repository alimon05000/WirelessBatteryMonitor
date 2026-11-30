using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.ViewModels;

namespace WirelessBatteryMonitor.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly ThemeService _themeService;
    private readonly DeviceMonitorService _monitorService;
    private IntPtr _hwnd;
    private IntPtr _devNotifyHandle;
    private bool _allowRealClose;

    public event EventHandler? FullExitRequested;

    public MainWindow(MainViewModel viewModel, ThemeService themeService, DeviceMonitorService monitorService)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _themeService = themeService;
        _monitorService = monitorService;
        DataContext = viewModel;

        _themeService.ThemeChanged += (_, isDark) => Dispatcher.BeginInvoke(() => ApplyDwm(isDark));
        StateChanged += (_, _) =>
        {
            RootGrid.Margin = WindowState == WindowState.Maximized
                ? new Thickness(7)
                : new Thickness(0);
            _viewModel.SetMainWindowVisible(IsVisible && WindowState != WindowState.Minimized);
        };
        IsVisibleChanged += (_, _) =>
        {
            _viewModel.SetMainWindowVisible(IsVisible && WindowState != WindowState.Minimized);
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        ApplyDwm(_themeService.IsDarkTheme);

        var source = HwndSource.FromHwnd(_hwnd);
        source?.AddHook(WndProc);
        _devNotifyHandle = DeviceNotificationNative.RegisterAllDeviceInterfaces(_hwnd);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == DeviceNotificationNative.WM_DEVICECHANGE)
        {
            int evt = wParam.ToInt32();
            if (evt is DeviceNotificationNative.DBT_DEVICEARRIVAL
                or DeviceNotificationNative.DBT_DEVICEREMOVECOMPLETE
                or DeviceNotificationNative.DBT_DEVNODES_CHANGED)
            {
                _monitorService.TriggerImmediateRefresh(debounceMs: 450);
            }
        }

        return IntPtr.Zero;
    }

    private void ApplyDwm(bool isDark)
    {
        if (_hwnd != IntPtr.Zero)
        {
            TaskbarNative.ApplyWindowDwmStyle(_hwnd, isDark, useBackdrop: false, isTransient: false);
        }
    }

    public void ShowAndActivate(bool openSettings = false)
    {
        if (openSettings)
            _viewModel.IsSettingsView = true;
        else
            _viewModel.IsDevicesView = true;

        BringToFront();
    }

    public void ShowAndActivateAudio()
    {
        _viewModel.IsAudioView = true;
        BringToFront();
    }

    private void BringToFront()
    {
        if (!IsVisible)
            Show();

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        _viewModel.SetMainWindowVisible(true);
    }

    public void ForceCloseForExit()
    {
        _allowRealClose = true;
        if (_devNotifyHandle != IntPtr.Zero)
        {
            DeviceNotificationNative.UnregisterDeviceNotification(_devNotifyHandle);
            _devNotifyHandle = IntPtr.Zero;
        }
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowRealClose && _viewModel.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        if (_devNotifyHandle != IntPtr.Zero)
        {
            DeviceNotificationNative.UnregisterDeviceNotification(_devNotifyHandle);
            _devNotifyHandle = IntPtr.Zero;
        }

        base.OnClosing(e);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.MinimizeToTrayOnClose)
            Hide();
        else
            FullExitRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnFullExitClick(object sender, RoutedEventArgs e)
        => FullExitRequested?.Invoke(this, EventArgs.Empty);
}
