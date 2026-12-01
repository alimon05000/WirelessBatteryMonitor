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

        _viewModel.TaskbarLayoutChanged += (_, _) => Dispatcher.BeginInvoke(UpdatePositionAndVisibility);
        SizeChanged += (_, _) => UpdatePositionAndVisibility();

        _positionTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(600)
        };
        _positionTimer.Tick += (_, _) => UpdatePositionAndVisibility();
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
        UpdatePositionAndVisibility();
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
        Dispatcher.BeginInvoke(UpdatePositionAndVisibility);
    }

    public void UpdatePositionAndVisibility()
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

        // Check if taskbar is currently hidden off-screen (auto-hide mode)
        IntPtr monitor = TaskbarNative.MonitorFromWindow(taskbarHwnd, TaskbarNative.MONITOR_DEFAULTTONEAREST);
        var mi = new TaskbarNative.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<TaskbarNative.MONITORINFO>() };
        if (TaskbarNative.GetMonitorInfo(monitor, ref mi) && TaskbarNative.IsTaskbarAutoHide())
        {
            // When auto-hide bottom taskbar is collapsed, only ~2px remain visible on screen
            int visibleHeight = Math.Min(tbRect.Bottom, mi.rcMonitor.Bottom) - Math.Max(tbRect.Top, mi.rcMonitor.Top);
            if (visibleHeight < 20)
            {
                if (IsVisible) Hide();
                return;
            }
        }

        if (!IsVisible)
        {
            Show();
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

        if (Math.Abs(Left - desiredLeft) > 0.5) Left = desiredLeft;
        if (Math.Abs(Top - desiredTop) > 0.5) Top = desiredTop;

        // Gently keep above Shell_TrayWnd without stealing focus
        if (_hwnd != IntPtr.Zero)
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
