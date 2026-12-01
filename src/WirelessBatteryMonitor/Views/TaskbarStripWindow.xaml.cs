using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.ViewModels;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Compact, translucent Windows 10/11 taskbar battery strip that aligns cleanly inside Shell_TrayWnd
/// next to TrayNotifyWnd, tracks taskbar geometry &amp; DPI, auto-hides in fullscreen, and opens the flyout on click.
/// </summary>
public partial class TaskbarStripWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _positionTimer;
    private IntPtr _hwnd;
    private IntPtr _winEventHook;
    private TaskbarNative.WinEventDelegate? _winEventDelegate;
    private bool _isClosing;
    private bool _cachedAutoHide;
    private long _lastAutoHideCheckMs;
    private double _lastLeft = double.NaN;
    private double _lastTop = double.NaN;

    public event EventHandler? StripClicked;
    public event EventHandler? AudioPillClicked;
    public event EventHandler? OpenMainWindowRequested;
    public event EventHandler? OpenAudioCenterRequested;
    public event EventHandler? NewQuickNoteRequested;
    public event EventHandler? QrFromClipboardRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? ExitRequested;

    public TaskbarStripWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _viewModel.TaskbarLayoutChanged += (_, _) => Dispatcher.BeginInvoke(() => UpdatePositionAndVisibility(forceTopmost: true));
        SizeChanged += (_, _) => UpdatePositionAndVisibility(forceTopmost: true);

        _positionTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(2000)
        };
        _positionTimer.Tick += (_, _) => UpdatePositionAndVisibility(forceTopmost: false);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        TaskbarNative.MakeToolWindowNoActivate(_hwnd);

        // Hook foreground window changes so we re-assert Z-order over Shell_TrayWnd and detect fullscreen instantly
        _winEventDelegate = OnForegroundChanged;
        _winEventHook = TaskbarNative.SetWinEventHook(
            TaskbarNative.EVENT_SYSTEM_FOREGROUND,
            TaskbarNative.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _winEventDelegate,
            0,
            0,
            TaskbarNative.WINEVENT_OUTOFCONTEXT);

        _positionTimer.Start();
        UpdatePositionAndVisibility(forceTopmost: true);
    }

    private void OnForegroundChanged(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => UpdatePositionAndVisibility(forceTopmost: true));
    }

    public void UpdatePositionAndVisibility(bool forceTopmost = true)
    {
        if (_isClosing) return;

        bool shouldShow = _viewModel.ShowTaskbarWidget && _viewModel.HasAnyTaskbarContent;
        if (!shouldShow)
        {
            if (IsVisible) Hide();
            return;
        }

        IntPtr taskbarHwnd = TaskbarNative.FindWindow("Shell_TrayWnd", null);
        if (taskbarHwnd == IntPtr.Zero || !TaskbarNative.IsWindowVisible(taskbarHwnd))
        {
            if (IsVisible) Hide();
            return;
        }

        if (_viewModel.TaskbarAutoHideOnFullscreen && TaskbarNative.IsFullscreenAppActive(_hwnd))
        {
            if (IsVisible) Hide();
            return;
        }

        if (!TaskbarNative.GetWindowRect(taskbarHwnd, out var tbRect) || tbRect.Width <= 0 || tbRect.Height <= 0)
            return;

        // Cache SHAppBarMessage auto-hide check for 10s to avoid frequent cross-process RPC to explorer.exe
        long nowMs = Environment.TickCount64;
        if (nowMs - _lastAutoHideCheckMs > 10_000)
        {
            _cachedAutoHide = TaskbarNative.IsTaskbarAutoHide();
            _lastAutoHideCheckMs = nowMs;
        }

        if (_cachedAutoHide)
        {
            IntPtr monitor = TaskbarNative.MonitorFromWindow(taskbarHwnd, TaskbarNative.MONITOR_DEFAULTTONEAREST);
            var mi = new TaskbarNative.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<TaskbarNative.MONITORINFO>() };
            if (TaskbarNative.GetMonitorInfo(monitor, ref mi))
            {
                int visibleHeight = Math.Min(tbRect.Bottom, mi.rcMonitor.Bottom) - Math.Max(tbRect.Top, mi.rcMonitor.Top);
                if (visibleHeight < 20)
                {
                    if (IsVisible) Hide();
                    return;
                }
            }
        }

        bool becameVisible = false;
        if (!IsVisible)
        {
            Show();
            becameVisible = true;
        }

        // Convert physical taskbar pixels to WPF DIPs for current monitor DPI
        double scale = 1.0;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            scale = source.CompositionTarget.TransformToDevice.M11;
        }
        else if (taskbarHwnd != IntPtr.Zero)
        {
            uint dpi = TaskbarNative.GetDpiForWindow(taskbarHwnd);
            if (dpi > 0) scale = dpi / 96.0;
        }

        double tbLeft = tbRect.Left / scale;
        double tbTop = tbRect.Top / scale;
        double tbRight = tbRect.Right / scale;
        double tbHeight = tbRect.Height / scale;

        // Find TrayNotifyWnd so we dock immediately to its left without overlapping system tray icons or clock!
        IntPtr trayHwnd = TaskbarNative.FindWindowEx(taskbarHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
        double anchorRight = tbRight - 140;
        if (trayHwnd != IntPtr.Zero && TaskbarNative.GetWindowRect(trayHwnd, out var trayRect) && trayRect.Left > tbRect.Left)
        {
            anchorRight = (trayRect.Left / scale) - 8;
        }

        double width = ActualWidth > 10 ? ActualWidth : DesiredSize.Width;
        double height = ActualHeight > 10 ? ActualHeight : DesiredSize.Height;
        if (width < 10) width = 120;
        if (height < 10) height = 28;

        double desiredLeft = anchorRight - width + _viewModel.TaskbarHorizontalOffset;
        double desiredTop = tbTop + (tbHeight - height) / 2.0;

        // Clamp safely inside taskbar bounds
        desiredLeft = Math.Clamp(desiredLeft, tbLeft + 8, Math.Max(tbLeft + 8, tbRight - width - 8));

        bool moved = false;
        if (Math.Abs(Left - desiredLeft) > 0.5 || double.IsNaN(_lastLeft))
        {
            Left = desiredLeft;
            _lastLeft = desiredLeft;
            moved = true;
        }
        if (Math.Abs(Top - desiredTop) > 0.5 || double.IsNaN(_lastTop))
        {
            Top = desiredTop;
            _lastTop = desiredTop;
            moved = true;
        }

        // Only call SetWindowPos when Z-order/visibility/geometry actually needs refreshing (avoids DWM churn!)
        if (_hwnd != IntPtr.Zero && (forceTopmost || becameVisible || moved))
        {
            TaskbarNative.SetWindowPos(
                _hwnd,
                TaskbarNative.HWND_TOPMOST,
                0, 0, 0, 0,
                TaskbarNative.SWP_NOMOVE | TaskbarNative.SWP_NOSIZE | TaskbarNative.SWP_NOACTIVATE);
        }
    }

    private void OnStripLeftClick(object sender, MouseButtonEventArgs e)
    {
        StripClicked?.Invoke(this, EventArgs.Empty);
    }

    private void OnAudioPillLeftClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        AudioPillClicked?.Invoke(this, EventArgs.Empty);
    }

    private void OnAudioPillMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        _viewModel.AudioCenter?.AdjustMasterVolumeByWheel(e.Delta > 0 ? 4 : -4);
    }

    private void OnAudioPillMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle)
        {
            e.Handled = true;
            _viewModel.AudioCenter?.ToggleMasterMuteCommand.Execute(null);
        }
    }

    private void OnMenuOpenMain(object sender, RoutedEventArgs e) => OpenMainWindowRequested?.Invoke(this, EventArgs.Empty);
    private void OnMenuOpenAudio(object sender, RoutedEventArgs e) => OpenAudioCenterRequested?.Invoke(this, EventArgs.Empty);
    private void OnMenuNewNote(object sender, RoutedEventArgs e) => NewQuickNoteRequested?.Invoke(this, EventArgs.Empty);
    private void OnMenuQrCode(object sender, RoutedEventArgs e) => QrFromClipboardRequested?.Invoke(this, EventArgs.Empty);
    private void OnMenuRefresh(object sender, RoutedEventArgs e) => _viewModel.RefreshCommand.Execute(null);
    private void OnMenuHideStrip(object sender, RoutedEventArgs e) => _viewModel.ShowTaskbarWidget = false;
    private void OnMenuOpenSettings(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    private void OnMenuExit(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, EventArgs.Empty);

    public void ShutdownCleanly()
    {
        _isClosing = true;
        _positionTimer.Stop();
        if (_winEventHook != IntPtr.Zero)
        {
            TaskbarNative.UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
        Close();
    }
}
