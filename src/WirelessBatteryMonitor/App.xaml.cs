using System.IO;
using WirelessBatteryMonitor.Localization;
using System.Text.Json;
using System.Windows;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.Audio;
using WirelessBatteryMonitor.Services.Customization;
using WirelessBatteryMonitor.Services.DeviceControl;
using WirelessBatteryMonitor.Services.PcRgb;
using WirelessBatteryMonitor.Services.Tools;
using WirelessBatteryMonitor.Services.Winter;
using WirelessBatteryMonitor.ViewModels;
using WirelessBatteryMonitor.Views;

namespace WirelessBatteryMonitor;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\WirelessBatteryMonitor_SingleInstance_Mutex_v1";
    private const string WakeupEventName = @"Local\WirelessBatteryMonitor_Wakeup_Event_v1";
    private static string PendingQrPayloadPath => Path.Combine(Path.GetTempPath(), "wbm_pending_qr.txt");

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _wakeupEvent;
    private RegisteredWaitHandle? _wakeupRegistration;

    private SettingsService? _settingsService;
    private StartupService? _startupService;
    private ThemeService? _themeService;
    private DeviceMonitorService? _monitorService;
    private InputRemapService? _remapService;
    private DeviceControlService? _deviceControlService;
    private NetworkSpeedService? _networkSpeedService;
    private AudioCenterService? _audioCenterService;
    private NotesService? _notesService;
    private GlobalHotkeyService? _globalHotkeyService;
    private RightClickQrService? _rightClickQrService;
    private FloatingNotesManager? _floatingNotesManager;
    private WinterDesktopService? _winterDesktopService;
    private CatCursorService? _catCursorService;
    private PcRgbStudioService? _pcRgbStudioService;
    private WindhawkCustomizationService? _windhawkCustomizationService;
    private UpdateService? _updateService;
    private NotificationService? _notificationService;
    private TrayIconService? _trayIconService;
    private DeviceControlViewModel? _deviceControlViewModel;
    private AudioCenterViewModel? _audioCenterViewModel;
    private NotesManagerViewModel? _notesManagerViewModel;
    private PcRgbViewModel? _pcRgbViewModel;
    private WindowsCustomizationViewModel? _windowsCustomizationViewModel;
    private MainViewModel? _mainViewModel;
    private MainWindow? _mainWindow;
    private TrayFlyoutWindow? _flyoutWindow;
    private TaskbarStripWindow? _taskbarStripWindow;
    private QrPopupWindow? _qrPopupWindow;
    private QrContextPillWindow? _qrContextPillWindow;
    private bool _isShuttingDown;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Diagnostic CLI mode (--dump-devices) for automated verification / troubleshooting without UI lock
        if (e.Args.Any(a => a.Equals("--dump-devices", StringComparison.OrdinalIgnoreCase)))
        {
            await RunHeadlessDiagnosticsAsync();
            Shutdown(0);
            return;
        }

        // Elevated atomic worker mode (--apply-windhawk-plan "<plan.json>") for single-UAC Windows 11 styling apply
        for (int i = 0; i < e.Args.Length - 1; i++)
        {
            if (e.Args[i].Equals("--apply-windhawk-plan", StringComparison.OrdinalIgnoreCase))
            {
                int exitCode = WindhawkCustomizationService.ExecutePlanFileElevated(e.Args[i + 1]);
                Shutdown(exitCode);
                return;
            }
        }

        // Check for Explorer ".url" right-click ("--qr-file <path>") or direct "--qr <payload>"
        string? startupQrPayload = ParseStartupQrPayload(e.Args);

        // Enforce single running instance; if already running, wake existing instance (or deliver pending QR payload)
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(startupQrPayload))
                    File.WriteAllText(PendingQrPayloadPath, startupQrPayload);

                using var existingEvent = EventWaitHandle.OpenExisting(WakeupEventName);
                existingEvent.Set();
            }
            catch { }

            Shutdown(0);
            return;
        }

        _wakeupEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeupEventName);
        _wakeupRegistration = ThreadPool.RegisterWaitForSingleObject(
            _wakeupEvent,
            (_, _) => Dispatcher.BeginInvoke(HandleExternalWakeup),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        DispatcherUnhandledException += (_, args) =>
        {
            LogService.Error($"Unhandled UI exception: {args.Exception}");
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            LogService.Error($"Unhandled domain exception: {args.ExceptionObject}");
        };

        LogService.Info($"Starting Wireless Device Battery Monitor {UpdateService.CurrentVersionDisplay}...");

        _settingsService = new SettingsService();
        UiText.Language = _settingsService.Current.Language;
        Themes.MacOsMotion.AnimationsEnabled = _settingsService.Current.MacOsAnimationsEnabled;
        TactileFeedbackPlayer.Enabled = _settingsService.Current.TactileSoundFeedback;
        _startupService = new StartupService();
        _startupService.SyncIfEnabled(_settingsService.Current.StartWithWindows);

        _themeService = new ThemeService(_settingsService);
        _themeService.ApplyCurrentTheme();

        _monitorService = new DeviceMonitorService(_settingsService);
        _remapService = new InputRemapService(Dispatcher);
        _deviceControlService = new DeviceControlService(_settingsService, _monitorService, _remapService);
        _networkSpeedService = new NetworkSpeedService(_settingsService);
        _audioCenterService = new AudioCenterService();
        _updateService = new UpdateService();
        _trayIconService = new TrayIconService(
            _settingsService.Current.ShowTaskbarWidget,
            _settingsService.Current.ShowNetworkSpeedInTaskbar,
            _settingsService.Current.ShowAudioWidgetInTaskbar,
            _settingsService.Current.Winter.Enabled);
        _notificationService = new NotificationService(
            _settingsService,
            fallbackBalloon: (title, msg, warn) => Dispatcher.BeginInvoke(() => _trayIconService?.ShowBalloonFallback(title, msg, warn)));

        _deviceControlViewModel = new DeviceControlViewModel(_settingsService, _deviceControlService, Dispatcher);
        _audioCenterViewModel = new AudioCenterViewModel(_audioCenterService, Dispatcher);
        _notesService = new NotesService();
        _floatingNotesManager = new FloatingNotesManager(_notesService, _notificationService, Dispatcher);
        _notesManagerViewModel = new NotesManagerViewModel(_notesService, _floatingNotesManager, Dispatcher);
        _pcRgbStudioService = new PcRgbStudioService(_settingsService);
        _pcRgbViewModel = new PcRgbViewModel(_settingsService, _pcRgbStudioService, Dispatcher);
        _windhawkCustomizationService = new WindhawkCustomizationService();
        _windowsCustomizationViewModel = new WindowsCustomizationViewModel(_windhawkCustomizationService, Dispatcher);

        _mainViewModel = new MainViewModel(
            _settingsService,
            _monitorService,
            _startupService,
            _themeService,
            Dispatcher,
            _networkSpeedService,
            _updateService,
            _notificationService)
        {
            DeviceControl = _deviceControlViewModel,
            AudioCenter = _audioCenterViewModel,
            NotesManager = _notesManagerViewModel,
            PcRgb = _pcRgbViewModel,
            WindowsCustomization = _windowsCustomizationViewModel
        };

        _pcRgbStudioService.Start();

        _mainViewModel.UpdateInstallLaunched += (_, _) => Dispatcher.BeginInvoke(ShutdownApplication);

        _trayIconService.UpdateProfilesMenu(_deviceControlService.AllProfiles, _deviceControlService.ActiveProfile.Id);
        _trayIconService.ProfileSelected += (_, profileId) => Dispatcher.BeginInvoke(async () =>
        {
            if (_deviceControlViewModel is not null)
                await _deviceControlViewModel.SwitchProfileAsync(profileId);
        });
        _deviceControlService.ActiveProfileChanged += (_, profile) => Dispatcher.BeginInvoke(() =>
        {
            _trayIconService?.UpdateProfilesMenu(_deviceControlService.AllProfiles, profile.Id);
        });

        _mainWindow = new MainWindow(_mainViewModel, _themeService, _monitorService);
        _flyoutWindow = new TrayFlyoutWindow(_mainViewModel);
        _taskbarStripWindow = new TaskbarStripWindow(_mainViewModel);
        _qrPopupWindow = new QrPopupWindow();
        _qrContextPillWindow = new QrContextPillWindow();
        _globalHotkeyService = new GlobalHotkeyService(_settingsService);
        _rightClickQrService = new RightClickQrService(Dispatcher);
        _winterDesktopService = new WinterDesktopService(_settingsService, Dispatcher);
        _catCursorService = new CatCursorService(_settingsService, Dispatcher);

        _audioCenterViewModel.MasterVolumeChanged += (_, _) => _catCursorService?.NotifyVolumeChanged();

        _mainViewModel.ApplyHotkeyRegistrationStatus(_globalHotkeyService.LastStatus);

        // Wire global hotkeys, right-click QR detector, QR popup, and floating overlay notes
        _globalHotkeyService.QrCodeHotkeyPressed += (_, _) => _ = TriggerQrFromSelectionAsync();
        _globalHotkeyService.QuickNoteHotkeyPressed += (_, _) => _floatingNotesManager.OpenNewQuickNote(isTemporary: true);
        _globalHotkeyService.ToggleAllNotesHotkeyPressed += (_, _) => _floatingNotesManager.ToggleAllDesktopNotesVisibility();

        _rightClickQrService.IsPointInsideQrPill = (x, y) => _qrContextPillWindow?.ContainsScreenPoint(x, y) ?? false;
        _qrContextPillWindow.IsVisibleChanged += (_, _) =>
            _rightClickQrService.NotifyPillVisibilityChanged(_qrContextPillWindow.IsVisible);
        _rightClickQrService.ShowRightClickQrPillRequested += (_, args) =>
            _qrContextPillWindow.ShowNearCursor(args.ScreenX, args.ScreenY, args.PreCapturedText);
        _rightClickQrService.DismissRightClickQrPillRequested += (_, _) => _qrContextPillWindow.HidePill();

        _qrContextPillWindow.QrActionClicked += (_, data) =>
            _ = TriggerQrFromRightClickAsync(data.ScreenX, data.ScreenY, data.PreCapturedText);

        _floatingNotesManager.OpenQrFromNoteRequested += (_, text) => _qrPopupWindow.ShowForPayload(text);
        _notesManagerViewModel.OpenQrToolRequested += (_, _) => OpenQrFromClipboard();

        _mainWindow.HotkeyRecordingChanged += (_, recording) =>
        {
            if (recording) _globalHotkeyService.Pause();
            else _mainViewModel.ApplyHotkeyRegistrationStatus(_globalHotkeyService.ReapplyFromSettings());
        };
        _mainViewModel.HotkeysChanged += (_, _) =>
            _mainViewModel.ApplyHotkeyRegistrationStatus(_globalHotkeyService.ReapplyFromSettings());
        _mainViewModel.RightClickQrSettingChanged += (_, enabled) =>
            _rightClickQrService.SetEnabled(enabled);

        _mainViewModel.WinterSettingsChanged += (_, _) =>
        {
            _winterDesktopService.ApplyCurrentSettings();
            _catCursorService.ApplyCurrentSettings();
            _trayIconService?.SetWinterState(
                _settingsService.Current.Winter.Enabled,
                _settingsService.Current.Winter.CursorTool,
                _settingsService.Current.Winter.RedWinterCursor);
            _trayIconService?.SetCatCursorState(_settingsService.Current.CatCursor.Enabled);
        };
        _mainViewModel.CatCursorSettingsChanged += (_, _) =>
        {
            _winterDesktopService.ApplyCurrentSettings();
            _catCursorService.ApplyCurrentSettings();
            _trayIconService?.SetCatCursorState(_settingsService.Current.CatCursor.Enabled);
            _trayIconService?.SetWinterState(
                _settingsService.Current.Winter.Enabled,
                _settingsService.Current.Winter.CursorTool,
                _settingsService.Current.Winter.RedWinterCursor);
        };
        _mainViewModel.TriggerSnowplowRequested += (_, _) => _winterDesktopService.TriggerSnowplowNow();
        _mainViewModel.SpawnSnowmanRequested += (_, _) => _winterDesktopService.SpawnSnowmanNow();
        _mainViewModel.ClearSnowRequested += (_, _) => _winterDesktopService.ClearAllSnow();
        _mainViewModel.QuickCreateNoteRequested += (_, _) => _floatingNotesManager.OpenNewQuickNote(isTemporary: true);
        _mainViewModel.QuickOpenQrRequested += (_, _) => OpenQrFromClipboard();

        _winterDesktopService.SettingsExternallyChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _mainViewModel.RefreshWinterStateFromSettings();
            _trayIconService?.SetWinterState(
                _settingsService.Current.Winter.Enabled,
                _settingsService.Current.Winter.CursorTool,
                _settingsService.Current.Winter.RedWinterCursor);
        });

        _rightClickQrService.SetEnabled(_settingsService.Current.EnableRightClickQrMenu);

        // Wire UI & tray interactions
        _trayIconService.LeftClick += (_, _) => Dispatcher.BeginInvoke(() => _flyoutWindow.Toggle(openAudioTab: false));
        _trayIconService.OpenMainWindowRequested += (_, _) => Dispatcher.BeginInvoke(() => _mainWindow.ShowAndActivate(openSettings: false));
        _trayIconService.OpenAudioCenterRequested += (_, _) => Dispatcher.BeginInvoke(() => _mainWindow.ShowAndActivateAudio());
        _trayIconService.NewQuickNoteRequested += (_, _) => Dispatcher.BeginInvoke(() => _floatingNotesManager.OpenNewQuickNote(isTemporary: true));
        _trayIconService.QrFromClipboardRequested += (_, _) => Dispatcher.BeginInvoke(OpenQrFromClipboard);
        _trayIconService.OpenSettingsRequested += (_, _) => Dispatcher.BeginInvoke(() => _mainWindow.ShowAndActivate(openSettings: true));
        _trayIconService.RefreshRequested += (_, _) => Dispatcher.BeginInvoke(() => _mainViewModel.RefreshCommand.Execute(null));
        _trayIconService.ToggleTaskbarWidgetRequested += (_, enabled) => Dispatcher.BeginInvoke(() => _mainViewModel.ShowTaskbarWidget = enabled);
        _trayIconService.ToggleAudioWidgetRequested += (_, enabled) => Dispatcher.BeginInvoke(() => _mainViewModel.ShowAudioWidgetInTaskbar = enabled);
        _trayIconService.ToggleNetworkSpeedRequested += (_, enabled) => Dispatcher.BeginInvoke(() => _mainViewModel.ShowNetworkSpeedInTaskbar = enabled);
        _trayIconService.ToggleWinterModeRequested += (_, enabled) => Dispatcher.BeginInvoke(() => _mainViewModel.WinterEnabled = enabled);
        _trayIconService.WinterToolSelected += (_, tool) => _winterDesktopService.SetCursorTool(tool);
        _trayIconService.ToggleRedWinterCursorRequested += (_, enabled) => _winterDesktopService.ToggleRedWinterCursor(enabled);
        _trayIconService.ToggleCatCursorRequested += (_, enabled) => Dispatcher.BeginInvoke(() => _mainViewModel.CatCursorEnabled = enabled);
        _trayIconService.ClearAllSnowRequested += (_, _) => _winterDesktopService.ClearAllSnow();
        _trayIconService.TriggerSnowplowRequested += (_, _) => _winterDesktopService.TriggerSnowplowNow();
        _trayIconService.ExitRequested += (_, _) => Dispatcher.BeginInvoke(ShutdownApplication);

        _flyoutWindow.OpenMainWindowRequested += (_, _) => _mainWindow.ShowAndActivate(openSettings: false);
        _flyoutWindow.OpenAudioCenterRequested += (_, _) => _mainWindow.ShowAndActivateAudio();
        _flyoutWindow.OpenSettingsRequested += (_, _) => _mainWindow.ShowAndActivate(openSettings: true);

        _taskbarStripWindow.StripClicked += (_, _) => _flyoutWindow.Toggle(openAudioTab: false);
        _taskbarStripWindow.AudioPillClicked += (_, _) => _flyoutWindow.Toggle(openAudioTab: true);
        _taskbarStripWindow.OpenMainWindowRequested += (_, _) => _mainWindow.ShowAndActivate(openSettings: false);
        _taskbarStripWindow.OpenAudioCenterRequested += (_, _) => _mainWindow.ShowAndActivateAudio();
        _taskbarStripWindow.NewQuickNoteRequested += (_, _) => _floatingNotesManager.OpenNewQuickNote(isTemporary: true);
        _taskbarStripWindow.QrFromClipboardRequested += (_, _) => OpenQrFromClipboard();
        _taskbarStripWindow.OpenSettingsRequested += (_, _) => _mainWindow.ShowAndActivate(openSettings: true);
        _taskbarStripWindow.ExitRequested += (_, _) => ShutdownApplication();

        _mainWindow.FullExitRequested += (_, _) => ShutdownApplication();

        // Wire device monitoring -> tray tooltip/icon & Windows toast notifications
        _monitorService.DevicesUpdated += (_, devices) =>
        {
            _notificationService.ProcessDeviceReadings(devices);
            Dispatcher.BeginInvoke(() =>
            {
                _trayIconService?.UpdateState(
                    devices,
                    _themeService.IsTaskbarDark,
                    _settingsService.Current.ShowTaskbarWidget);
            });
        };

        _monitorService.DeviceConnected += (_, device) => _notificationService.NotifyDeviceConnected(device);
        _monitorService.DeviceDisconnected += (_, device) => _notificationService.NotifyDeviceDisconnected(device);

        _themeService.TaskbarThemeChanged += (_, isDark) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _trayIconService?.UpdateState(
                    _monitorService.CurrentDevices,
                    isDark,
                    _settingsService.Current.ShowTaskbarWidget);
            });
        };

        _settingsService.SettingsChanged += (_, settings) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _trayIconService?.UpdateState(
                    _monitorService.CurrentDevices,
                    _themeService.IsTaskbarDark,
                    settings.ShowTaskbarWidget,
                    settings.ShowNetworkSpeedInTaskbar,
                    settings.ShowAudioWidgetInTaskbar);
            });
        };

        bool startMinimized =
            e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)) ||
            _settingsService.Current.StartMinimized;

        // Ensure MainWindow HWND is created even when starting minimized so WM_DEVICECHANGE works immediately!
        if (startMinimized)
        {
            var helper = new System.Windows.Interop.WindowInteropHelper(_mainWindow);
            helper.EnsureHandle();
        }
        else
        {
            _mainWindow.Show();
        }

        // Start taskbar strip lifecycle (auto-shows once active wireless devices appear)
        _taskbarStripWindow.UpdatePositionAndVisibility();

        // Restore pinned/open floating notes on desktop, optional winter mode, and show post-update "Что нового" notification & banner
        _floatingNotesManager.RestoreOpenDesktopNotes();
        _winterDesktopService.ApplyCurrentSettings();
        _catCursorService.ApplyCurrentSettings();
        _trayIconService.SetWinterState(
            _settingsService.Current.Winter.Enabled,
            _settingsService.Current.Winter.CursorTool,
            _settingsService.Current.Winter.RedWinterCursor);
        _trayIconService.SetCatCursorState(_settingsService.Current.CatCursor.Enabled);
        _mainViewModel.CheckAndShowPostUpdateWhatsNew();

        if (!string.IsNullOrWhiteSpace(startupQrPayload))
            _qrPopupWindow.ShowForPayload(startupQrPayload);

        // Start background hardware polling, optional network speed monitor, device control studio & auto-update check
        _monitorService.Start();
        _networkSpeedService.StartIfEnabled();
        _ = _deviceControlService.InitializeAsync();

        if (_settingsService.Current.AutoCheckUpdates)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(6));
                    if (!_isShuttingDown && _mainViewModel is not null)
                        await _mainViewModel.CheckForUpdatesAsync(silent: true);
                }
                catch { }
            });
        }
    }

    private static async Task RunHeadlessDiagnosticsAsync()
    {
        try
        {
            var tempSettingsPath = Path.Combine(Path.GetTempPath(), $"wbm_diag_{Guid.NewGuid():N}.json");
            var settings = new SettingsService(tempSettingsPath);
            using var monitor = new DeviceMonitorService(settings);
            await monitor.RefreshNowAsync();

            var devices = monitor.CurrentDevices;
            var allHids = Native.HidNative.EnumerateHidDevices();
            var vendorHids = allHids
                .Where(h => h.VendorId != 0 && (h.UsagePage >= 0xFF00 || (h.UsagePage == 0x01 && h.Usage is 0x04 or 0x05)))
                .Select(h => new
                {
                    vid = $"0x{h.VendorId:X4}",
                    pid = $"0x{h.ProductId:X4}",
                    usagePage = $"0x{h.UsagePage:X4}",
                    usage = $"0x{h.Usage:X4}",
                    inLen = h.InputReportLength,
                    outLen = h.OutputReportLength,
                    featLen = h.FeatureReportLength,
                    product = h.ProductName,
                    manufacturer = h.ManufacturerName
                })
                .ToList();

            var payload = new
            {
                timestamp = DateTimeOffset.Now,
                bluetoothEnabled = monitor.IsBluetoothEnabled,
                deviceCount = devices.Count,
                devices = devices.Select(d => new
                {
                    d.Id,
                    d.Name,
                    type = d.DeviceType.ToString(),
                    connection = d.ConnectionType.ToString(),
                    d.IsConnected,
                    d.BatteryPercent,
                    batteryStatus = d.BatteryStatus.ToString(),
                    d.SourceProvider,
                    d.BatteryConfidence,
                    mac = d.FormattedMacAddress,
                    containerId = d.ContainerId?.ToString()
                }),
                vendorHidInterfaces = vendorHids
            };

            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            var outPath = Path.Combine(Path.GetTempPath(), "wbm_diagnostics.json");
            await File.WriteAllTextAsync(outPath, json);

            if (File.Exists(tempSettingsPath))
                File.Delete(tempSettingsPath);
        }
        catch (Exception ex)
        {
            LogService.Error($"Diagnostics mode error: {ex}");
        }
    }

    private void ShutdownApplication()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        LogService.Info("Shutting down Wireless Device Battery Monitor cleanly.");

        try { _taskbarStripWindow?.ShutdownCleanly(); } catch { }
        try { _flyoutWindow?.Close(); } catch { }
        try { _qrContextPillWindow?.Close(); } catch { }
        try { _qrPopupWindow?.Close(); } catch { }
        try { _floatingNotesManager?.Dispose(); } catch { }
        try { _winterDesktopService?.Dispose(); } catch { }
        try { _catCursorService?.Dispose(); } catch { }
        try { _pcRgbViewModel?.Dispose(); } catch { }
        try { _pcRgbStudioService?.Dispose(); } catch { }
        try { _globalHotkeyService?.Dispose(); } catch { }
        try { _rightClickQrService?.Dispose(); } catch { }
        try { _notesManagerViewModel?.Dispose(); } catch { }
        try { _notesService?.Dispose(); } catch { }
        try { _mainWindow?.ForceCloseForExit(); } catch { }
        try { _trayIconService?.Dispose(); } catch { }
        try { _notificationService?.Dispose(); } catch { }
        try { _networkSpeedService?.Dispose(); } catch { }
        try { _updateService?.Dispose(); } catch { }
        try { _audioCenterViewModel?.Dispose(); } catch { }
        try { _deviceControlViewModel?.Dispose(); } catch { }
        try { _deviceControlService?.Dispose(); } catch { }
        try { _remapService?.Dispose(); } catch { }
        try { _mainViewModel?.Dispose(); } catch { }
        try { _monitorService?.Dispose(); } catch { }
        try { _themeService?.Dispose(); } catch { }

        try { _wakeupRegistration?.Unregister(null); } catch { }
        try { _wakeupEvent?.Dispose(); } catch { }
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch { }

        Shutdown(0);
    }

    private static string? ParseStartupQrPayload(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--qr-file", StringComparison.OrdinalIgnoreCase))
                return RightClickQrService.ExtractUrlFromShortcutFile(args[i + 1]);
            if (args[i].Equals("--qr", StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private void HandleExternalWakeup()
    {
        try
        {
            if (File.Exists(PendingQrPayloadPath))
            {
                string payload = File.ReadAllText(PendingQrPayloadPath);
                try { File.Delete(PendingQrPayloadPath); } catch { }
                if (!string.IsNullOrWhiteSpace(payload))
                {
                    _qrPopupWindow?.ShowForPayload(payload);
                    return;
                }
            }
        }
        catch { }

        _mainWindow?.ShowAndActivate(openSettings: false);
    }

    private async Task TriggerQrFromSelectionAsync()
    {
        string? captured = await SelectionCaptureService.CaptureSelectedOrClipboardAsync();
        await Dispatcher.InvokeAsync(() => _qrPopupWindow?.ShowForPayload(captured));
    }

    private async Task TriggerQrFromRightClickAsync(int screenX, int screenY, string? preCapturedText)
    {
        string? payload = !string.IsNullOrWhiteSpace(preCapturedText)
            ? preCapturedText
            : await SelectionCaptureService.CaptureSelectedOrClipboardAsync();

        await Dispatcher.InvokeAsync(() => _qrPopupWindow?.ShowForPayload(payload, screenX, screenY));
    }

    private void OpenQrFromClipboard()
    {
        string? clip = null;
        try
        {
            if (System.Windows.Clipboard.ContainsText())
                clip = System.Windows.Clipboard.GetText();
        }
        catch { }
        _qrPopupWindow?.ShowForPayload(clip);
    }
}
