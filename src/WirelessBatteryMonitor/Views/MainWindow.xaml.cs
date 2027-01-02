using WirelessBatteryMonitor.Localization;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using WirelessBatteryMonitor.Models;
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
    public event EventHandler<bool>? HotkeyRecordingChanged;

    public MainWindow(MainViewModel viewModel, ThemeService themeService, DeviceMonitorService monitorService)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _themeService = themeService;
        _monitorService = monitorService;
        DataContext = viewModel;

        _themeService.ThemeChanged += (_, isDark) => Dispatcher.BeginInvoke(() => ApplyDwm(isDark));
        _viewModel.ActiveViewChanged += (_, _) => Dispatcher.BeginInvoke(PlayActiveSectionEntrance);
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
        PreviewKeyDown += OnMainWindowPreviewKeyDown;
    }

    private void OnMainWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Intuitive Ctrl+1..Ctrl+8 navigation between sections (skip while typing or recording hotkey)
        if (Keyboard.Modifiers != ModifierKeys.Control)
            return;

        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox)
            return;

        switch (e.Key)
        {
            case Key.D1: _viewModel.IsDevicesView = true; e.Handled = true; break;
            case Key.D2: _viewModel.IsAudioView = true; e.Handled = true; break;
            case Key.D3: _viewModel.IsNotesView = true; e.Handled = true; break;
            case Key.D4: _viewModel.IsControlView = true; e.Handled = true; break;
            case Key.D5: _viewModel.IsWinterView = true; e.Handled = true; break;
            case Key.D6: _viewModel.IsPcRgbView = true; e.Handled = true; break;
            case Key.D7: _viewModel.IsCustomizationView = true; e.Handled = true; break;
            case Key.D8: _viewModel.IsSettingsView = true; e.Handled = true; break;
        }
    }

    private void OnSettingsCategoryChanged(object sender, RoutedEventArgs e)
    {
        SettingsScrollViewer?.ScrollToHome();
        Themes.MacOsMotion.PlaySectionEntrance(SettingsScrollViewer);
    }

    private void PlayActiveSectionEntrance()
    {
        FrameworkElement? active =
            _viewModel.IsAudioView ? AudioSectionView :
            _viewModel.IsNotesView ? NotesSectionView :
            _viewModel.IsControlView ? ControlSectionView :
            _viewModel.IsWinterView ? WinterSectionView :
            _viewModel.IsPcRgbView ? PcRgbSectionView :
            _viewModel.IsCustomizationView ? CustomizationSectionView :
            _viewModel.IsSettingsView ? SettingsSectionView :
            DevicesSectionView;

        Themes.MacOsMotion.PlaySectionEntrance(active);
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
                HidNative.InvalidateDeviceCache();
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

    public void ShowAndActivateNotes()
    {
        _viewModel.IsNotesView = true;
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

    private void OnHotkeyBoxGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox tb)
        {
            HotkeyRecordingChanged?.Invoke(this, true);
            tb.Text = UiText.Get("Нажмите клавиши...");
        }
    }

    private void OnHotkeyBoxLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox tb && tb.Tag is string actionKey)
        {
            HotkeyRecordingChanged?.Invoke(this, false);
            RestoreHotkeyBoxText(tb, actionKey);
        }
    }

    private void OnHotkeyBoxPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox tb || tb.Tag is not string actionKey)
            return;

        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            Keyboard.ClearFocus();
            RestoreHotkeyBoxText(tb, actionKey);
            return;
        }

        if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            _viewModel.ClearHotkey(actionKey);
            Keyboard.ClearFocus();
            RestoreHotkeyBoxText(tb, actionKey);
            return;
        }

        if (HotkeyBinding.IsPureModifierKey(key))
            return;

        var binding = HotkeyBinding.TryFromWpfKey(key, Keyboard.Modifiers);
        if (binding is null)
        {
            tb.Text = UiText.Get("Нужен Ctrl / Alt / Shift / Win");
            return;
        }

        _viewModel.UpdateHotkey(actionKey, binding);
        Keyboard.ClearFocus();
        RestoreHotkeyBoxText(tb, actionKey);
    }

    private void OnClearHotkeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string actionKey)
        {
            _viewModel.ClearHotkey(actionKey);
            var box = actionKey switch
            {
                "qr" => QrHotkeyBox,
                "note" => NoteHotkeyBox,
                "toggleNotes" => ToggleNotesHotkeyBox,
                _ => null
            };
            if (box is not null)
                RestoreHotkeyBoxText(box, actionKey);
        }
    }

    private void RestoreHotkeyBoxText(System.Windows.Controls.TextBox tb, string actionKey)
    {
        tb.Text = actionKey switch
        {
            "qr" => _viewModel.QrCodeHotkeyText,
            "note" => _viewModel.QuickNoteHotkeyText,
            "toggleNotes" => _viewModel.ToggleAllNotesHotkeyText,
            _ => tb.Text
        };
    }
}
