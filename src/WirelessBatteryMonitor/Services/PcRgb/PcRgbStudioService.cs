using WirelessBatteryMonitor.Localization;
using System.Diagnostics;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.PcRgb;

/// <summary>
/// Unified PC RGB Studio orchestrator combining:
/// 1) OpenRGB SDK Server (1,000+ motherboards, ARGB fans, AIO coolers, RAM, GPUs, LED strips)
/// 2) Native Windows 11 Dynamic Lighting (Microsoft HID LampArray)
/// 3) Direct Native USB HID ARGB controllers (ASUS Aura USB, Gigabyte Fusion 2.0, Razer Chroma ARGB, NZXT)
/// Runs a clean, zero-stutter background frame loop ONLY when animations/preview are active (0% CPU for Static/Off).
/// </summary>
public sealed class PcRgbStudioService : IDisposable
{
    public const int PreviewLedCount = 24;

    private readonly SettingsService _settingsService;
    private readonly OpenRgbSdkClient _openRgbClient = new();
    private readonly OpenRgbEngineManager _engineManager = new();
    private readonly WindowsDynamicLightingBackend _lampArrayBackend = new();
    private readonly NativeUsbRgbBackend _usbBackend = new();
    private readonly PcRgbTelemetryService _telemetry = new();

    private readonly SemaphoreSlim _scanLock = new(1, 1);
    private readonly HashSet<int> _openRgbDirectModeInitialized = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private volatile bool _isUiPreviewActive;
    private volatile bool _dirtyHardwareFrame = true;
    private volatile bool _disposed;

    private IReadOnlyList<PcRgbDeviceDescriptor> _devices = Array.Empty<PcRgbDeviceDescriptor>();
    private PcHardwareRgbAudit _lastAudit;
    private readonly PcRgbColor[] _previewBuffer = new PcRgbColor[PreviewLedCount];

    public IReadOnlyList<PcRgbDeviceDescriptor> Devices => _devices;
    public PcHardwareRgbAudit LastAudit => _lastAudit;
    public bool IsOpenRgbConnected => _openRgbClient.IsConnected;

    public event EventHandler<IReadOnlyList<PcRgbDeviceDescriptor>>? DevicesChanged;
    public event EventHandler<PcHardwareRgbAudit>? AuditUpdated;
    public event EventHandler<PcRgbColor[]>? PreviewFrameRendered;
    public event EventHandler<double>? TelemetryTemperatureUpdated;

    public PcRgbStudioService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        _lastAudit = BuildQuickAudit(openRgbConnected: false, usbAudit: Array.Empty<string>(), lampCount: 0);
        _openRgbClient.DeviceListUpdatedByServer += (_, _) => _ = RefreshDevicesAsync(autoConnectOpenRgb: true);
    }

    public void Start()
    {
        if (_disposed || _loopTask is not null) return;
        _loopCts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunRenderLoopAsync(_loopCts.Token));

        // Non-blocking startup restore (optional auto-start OpenRGB + connect + restore lighting)
        _ = Task.Run(StartupInitializeAsync);
    }

    public void SetUiPreviewActive(bool active)
    {
        _isUiPreviewActive = active;
        if (active)
            _dirtyHardwareFrame = true;
    }

    public void NotifyConfigChanged()
    {
        _settingsService.Save();
        _dirtyHardwareFrame = true;
    }

    public PcRgbEffectConfig GetEffectiveConfig(string deviceId)
    {
        var settings = _settingsService.Current.PcRgb;
        if (!settings.Enabled)
        {
            return new PcRgbEffectConfig { Effect = PcRgbEffectType.Off, Brightness = 0 };
        }

        if (settings.DeviceOverrides.TryGetValue(deviceId, out var ov))
        {
            if (!ov.IsEnabled)
                return new PcRgbEffectConfig { Effect = PcRgbEffectType.Off, Brightness = 0 };
            if (!ov.SyncWithMaster && ov.CustomConfig is not null)
                return ov.CustomConfig;
        }

        return settings.MasterConfig;
    }

    public PcRgbDeviceOverride GetOrCreateOverride(string deviceId)
    {
        var settings = _settingsService.Current.PcRgb;
        if (!settings.DeviceOverrides.TryGetValue(deviceId, out var ov))
        {
            ov = new PcRgbDeviceOverride
            {
                DeviceId = deviceId,
                SyncWithMaster = true,
                IsEnabled = true,
                CustomConfig = settings.MasterConfig.Clone()
            };
            settings.DeviceOverrides[deviceId] = ov;
        }
        return ov;
    }

    public async Task<IReadOnlyList<PcRgbDeviceDescriptor>> RefreshDevicesAsync(
        bool autoConnectOpenRgb = true,
        CancellationToken ct = default)
    {
        await _scanLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = _settingsService.Current.PcRgb;
            var allDevices = new List<PcRgbDeviceDescriptor>();
            var ownedUsbVidPids = new HashSet<(ushort Vid, ushort Pid)>();

            // 1. OpenRGB SDK (Motherboards, ARGB headers, Fans, AIO Coolers, RAM, GPUs, LED Strips)
            if (autoConnectOpenRgb && !_openRgbClient.IsConnected)
            {
                await _openRgbClient.ConnectAsync(settings.OpenRgbHost, settings.OpenRgbPort, timeoutMs: 900, ct: ct).ConfigureAwait(false);
            }

            if (_openRgbClient.IsConnected)
            {
                var openRgbDevices = await _openRgbClient.GetAllControllersAsync(ct).ConfigureAwait(false);
                _openRgbDirectModeInitialized.Clear();
                foreach (var d in openRgbDevices)
                {
                    allDevices.Add(d);
                    if (d.UsbVendorId != 0 && d.UsbProductId != 0)
                        ownedUsbVidPids.Add((d.UsbVendorId, d.UsbProductId));
                }
            }

            // 2. Native Windows 11 Dynamic Lighting (Microsoft HID LampArray)
            var lampDevices = await _lampArrayBackend.DiscoverDevicesAsync(ct).ConfigureAwait(false);
            foreach (var d in lampDevices)
            {
                if (d.UsbVendorId != 0 && d.UsbProductId != 0 && ownedUsbVidPids.Contains((d.UsbVendorId, d.UsbProductId)))
                    continue; // Avoid double-control if OpenRGB already controls this exact USB device
                allDevices.Add(d);
                if (d.UsbVendorId != 0 && d.UsbProductId != 0)
                    ownedUsbVidPids.Add((d.UsbVendorId, d.UsbProductId));
            }

            // 3. Direct Built-in USB HID ARGB Controllers (when not already owned by OpenRGB or LampArray)
            var usbDirect = _usbBackend.DiscoverDirectControllableDevices();
            foreach (var d in usbDirect)
            {
                if (d.UsbVendorId != 0 && d.UsbProductId != 0 && ownedUsbVidPids.Contains((d.UsbVendorId, d.UsbProductId)))
                    continue;
                allDevices.Add(d);
            }

            // Build hardware diagnostic audit
            var usbAudit = _usbBackend.AuditUsbRgbControllers();
            _lastAudit = BuildQuickAudit(
                openRgbConnected: _openRgbClient.IsConnected,
                usbAudit: usbAudit,
                lampCount: lampDevices.Count);

            _devices = allDevices;
            _dirtyHardwareFrame = true;

            AuditUpdated?.Invoke(this, _lastAudit);
            DevicesChanged?.Invoke(this, _devices);
            return _devices;
        }
        finally
        {
            _scanLock.Release();
        }
    }

    public async Task<(bool Success, string Message)> InstallAndStartOpenRgbAsync(
        bool runAsAdmin = true,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var install = _engineManager.DetectInstallation();
        if (!install.IsInstalled)
        {
            var dl = await _engineManager.DownloadAndInstallOfficialAsync(progress, ct).ConfigureAwait(false);
            if (!dl.Success)
                return (false, dl.Message);
        }

        return await StartOpenRgbAndConnectAsync(runAsAdmin, progress, ct).ConfigureAwait(false);
    }

    public async Task<(bool Success, string Message)> StartOpenRgbAndConnectAsync(
        bool runAsAdmin = true,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var settings = _settingsService.Current.PcRgb;

        if (!_openRgbClient.IsConnected)
        {
            // First check if OpenRGB server is already listening
            if (await _openRgbClient.ConnectAsync(settings.OpenRgbHost, settings.OpenRgbPort, timeoutMs: 700, ct: ct).ConfigureAwait(false))
            {
                await RefreshDevicesAsync(autoConnectOpenRgb: true, ct).ConfigureAwait(false);
                return (true, UiText.Format("Подключено к OpenRGB SDK. Найдено устройств: {0}.", _devices.Count));
            }

            progress?.Report(runAsAdmin
                ? UiText.Get("Запускаем OpenRGB SDK с правами администратора (подтвердите UAC для доступа к плате, кулерам и ОЗУ)...")
                : UiText.Get("Запускаем OpenRGB SDK в фоне..."));

            var launch = _engineManager.LaunchSdkServer(settings.OpenRgbPort, runAsAdmin);
            if (!launch.Started)
                return (false, launch.Message);

            // Wait up to 22 seconds for OpenRGB hardware detection + SDK port startup
            progress?.Report(UiText.Get("Идёт сканирование материнской платы, кулеров ARGB, ОЗУ и видеокарты..."));
            bool connected = false;
            for (int attempt = 0; attempt < 28 && !ct.IsCancellationRequested; attempt++)
            {
                await Task.Delay(800, ct).ConfigureAwait(false);
                if (await _openRgbClient.ConnectAsync(settings.OpenRgbHost, settings.OpenRgbPort, timeoutMs: 700, ct: ct).ConfigureAwait(false))
                {
                    connected = true;
                    break;
                }
            }

            if (!connected)
            {
                await RefreshDevicesAsync(autoConnectOpenRgb: false, ct).ConfigureAwait(false);
                return (false, UiText.Get("OpenRGB запущен, но SDK-сервер ещё завершает сканирование. Нажмите «Найти все контроллеры» через пару секунд."));
            }
        }

        await RefreshDevicesAsync(autoConnectOpenRgb: true, ct).ConfigureAwait(false);
        return (true, _devices.Count > 0
            ? UiText.Format("OpenRGB подключён! Обнаружено RGB-контроллеров: {0}.", _devices.Count)
            : UiText.Get("OpenRGB SDK подключён, но управляемые RGB-контроллеры на этом ПК не найдены."));
    }

    public bool OpenOpenRgbWindow() => _engineManager.OpenOpenRgbWindow();
    public bool OpenWindowsDynamicLightingSettings() => WindowsDynamicLightingBackend.OpenWindowsDynamicLightingSettings();

    public async Task<bool> ResizeZoneAsync(string deviceId, int zoneIndex, int newLedCount, CancellationToken ct = default)
    {
        var dev = _devices.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
        if (dev is null || dev.Backend != PcRgbBackendKind.OpenRgbSdk || dev.OpenRgbIndex < 0)
            return false;

        bool ok = await _openRgbClient.ResizeZoneAsync(dev.OpenRgbIndex, zoneIndex, newLedCount, ct).ConfigureAwait(false);
        if (ok)
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            await RefreshDevicesAsync(autoConnectOpenRgb: true, ct).ConfigureAwait(false);
        }
        return ok;
    }

    public async Task<bool> ApplyHardwareModeAsync(
        string deviceId,
        int hardwareModeIndex,
        PcRgbColor color,
        int brightnessPercent,
        int speedPercent,
        bool saveToFlash = false,
        CancellationToken ct = default)
    {
        var dev = _devices.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
        if (dev is null || dev.Backend != PcRgbBackendKind.OpenRgbSdk || dev.OpenRgbIndex < 0)
            return false;

        if (hardwareModeIndex < 0 || hardwareModeIndex >= dev.HardwareModes.Count)
            return false;

        var raw = dev.HardwareModes[hardwareModeIndex];
        uint scaledSpeed = ScaleRange(raw.SpeedMin, raw.SpeedMax, speedPercent);
        uint scaledBright = ScaleRange(raw.BrightnessMin, raw.BrightnessMax, brightnessPercent);

        var updatedColors = raw.Colors.Count > 0
            ? Enumerable.Repeat(color, raw.Colors.Count).ToList()
            : (raw.ColorsMax > 0 ? new List<PcRgbColor> { color } : new List<PcRgbColor>());

        var modeToSend = raw with
        {
            Speed = raw.HasSpeed ? scaledSpeed : raw.Speed,
            Brightness = raw.HasBrightness ? scaledBright : raw.Brightness,
            Colors = updatedColors
        };

        bool ok = await _openRgbClient.UpdateModeAsync(dev.OpenRgbIndex, modeToSend, saveToFlash, ct).ConfigureAwait(false);
        if (ok)
        {
            _openRgbDirectModeInitialized.Remove(dev.OpenRgbIndex);
            var ov = GetOrCreateOverride(deviceId);
            ov.SyncWithMaster = false;
            ov.CustomConfig.UseHardwareMode = true;
            ov.CustomConfig.HardwareModeIndex = hardwareModeIndex;
            ov.CustomConfig.HardwareModeName = raw.Name;
            _settingsService.Save();
        }
        return ok;
    }

    public void BlackoutAll()
    {
        var settings = _settingsService.Current.PcRgb;
        settings.MasterConfig.Effect = PcRgbEffectType.Off;
        settings.MasterConfig.Brightness = 0;
        foreach (var ov in settings.DeviceOverrides.Values)
        {
            if (ov.CustomConfig is not null)
            {
                ov.CustomConfig.UseHardwareMode = false;
                ov.CustomConfig.Effect = PcRgbEffectType.Off;
            }
        }
        _settingsService.Save();
        _dirtyHardwareFrame = true;
    }

    private async Task StartupInitializeAsync()
    {
        try
        {
            await Task.Delay(1800).ConfigureAwait(false);
            var settings = _settingsService.Current.PcRgb;

            if (settings.AutoStartOpenRgbEngine && !_openRgbClient.IsConnected)
            {
                var install = _engineManager.DetectInstallation();
                if (install.IsInstalled && !install.IsRunning)
                {
                    // Silent non-UAC auto-start on boot (doesn't annoy user with UAC popup at login)
                    _engineManager.LaunchSdkServer(settings.OpenRgbPort, runAsAdmin: false);
                    await Task.Delay(3500).ConfigureAwait(false);
                }
            }

            if (settings.RestoreOnStartup)
            {
                await RefreshDevicesAsync(autoConnectOpenRgb: true).ConfigureAwait(false);
            }
            else
            {
                // Still inspect local status without forcing color push
                await RefreshDevicesAsync(autoConnectOpenRgb: true).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"PC RGB startup init warning: {ex.Message}");
        }
    }

    private async Task RunRenderLoopAsync(CancellationToken ct)
    {
        PcRgbColor[] scratch = new PcRgbColor[256];

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var settings = _settingsService.Current.PcRgb;
                var devices = _devices;

                bool masterAnim = settings.Enabled && PcRgbEffectsEngine.RequiresAnimationLoop(settings.MasterConfig);
                bool anyDeviceAnim = settings.Enabled && devices.Any(d => PcRgbEffectsEngine.RequiresAnimationLoop(GetEffectiveConfig(d.Id)));
                bool needAudio = IsEffectActive(PcRgbEffectType.AudioPulse, settings, devices);
                bool needAmbilight = IsEffectActive(PcRgbEffectType.ScreenAmbilight, settings, devices);
                bool needThermal = IsEffectActive(PcRgbEffectType.ThermalCpu, settings, devices);

                bool shouldTickPreview = _isUiPreviewActive && (masterAnim || _dirtyHardwareFrame);
                bool shouldTickHardware = devices.Count > 0 && (anyDeviceAnim || _dirtyHardwareFrame);

                if (!shouldTickPreview && !shouldTickHardware)
                {
                    await Task.Delay(120, ct).ConfigureAwait(false);
                    continue;
                }

                double nowSec = _clock.Elapsed.TotalSeconds;
                var telemetry = _telemetry.Sample(needAudio, needAmbilight, needThermal);

                if (needThermal && _isUiPreviewActive)
                    TelemetryTemperatureUpdated?.Invoke(this, telemetry.CpuTemperatureCelsius);

                // 1. Render live UI preview strip whenever RGB tab is visible
                if (_isUiPreviewActive)
                {
                    var previewCfg = settings.Enabled
                        ? settings.MasterConfig
                        : new PcRgbEffectConfig { Effect = PcRgbEffectType.Off, Brightness = 0 };
                    PcRgbEffectsEngine.RenderFrame(previewCfg, nowSec, telemetry, _previewBuffer);
                    var copy = new PcRgbColor[PreviewLedCount];
                    Array.Copy(_previewBuffer, copy, PreviewLedCount);
                    PreviewFrameRendered?.Invoke(this, copy);
                }

                // 2. Push frame to every connected hardware controller
                if (shouldTickHardware)
                {
                    _dirtyHardwareFrame = false;

                    foreach (var dev in devices)
                    {
                        if (ct.IsCancellationRequested) break;
                        var cfg = GetEffectiveConfig(dev.Id);
                        if (cfg.UseHardwareMode) continue;

                        int ledCount = Math.Clamp(dev.LedCount, 1, 2048);
                        if (scratch.Length < ledCount)
                            scratch = new PcRgbColor[ledCount];

                        var mem = scratch.AsMemory(0, ledCount);
                        PcRgbEffectsEngine.RenderFrame(cfg, nowSec, telemetry, mem.Span);

                        await PushDeviceFrameAsync(dev, mem, cfg.Brightness / 100.0, ct).ConfigureAwait(false);
                    }
                }
                else
                {
                    _dirtyHardwareFrame = false;
                }

                int fps = Math.Clamp(settings.TargetFps, 10, 60);
                int delayMs = Math.Clamp(1000 / fps, 16, 100);
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LogService.Warn($"PC RGB render loop tick warning: {ex.Message}");
                try { await Task.Delay(350, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task PushDeviceFrameAsync(PcRgbDeviceDescriptor dev, ReadOnlyMemory<PcRgbColor> colors, double brightnessNorm, CancellationToken ct)
    {
        switch (dev.Backend)
        {
            case PcRgbBackendKind.OpenRgbSdk:
                if (_openRgbClient.IsConnected && dev.OpenRgbIndex >= 0)
                {
                    if (!_openRgbDirectModeInitialized.Contains(dev.OpenRgbIndex) && dev.SupportsDirectMode)
                    {
                        await _openRgbClient.SetCustomModeAsync(dev.OpenRgbIndex, ct).ConfigureAwait(false);
                        _openRgbDirectModeInitialized.Add(dev.OpenRgbIndex);
                    }
                    await _openRgbClient.UpdateLedsAsync(dev.OpenRgbIndex, colors, ct).ConfigureAwait(false);
                }
                break;

            case PcRgbBackendKind.WindowsDynamicLighting:
                // RenderFrame already applies brightness scaling to RGB channels; pass 1.0 when lit so we don't double-dim
                _lampArrayBackend.TryApplyColors(dev.NativeId, colors.Span, brightnessNorm > 0.001 ? 1.0 : 0.0);
                break;

            case PcRgbBackendKind.NativeUsbHid:
                _usbBackend.TryApplyColors(dev.Id, colors.Span);
                break;
        }
    }

    private bool IsEffectActive(PcRgbEffectType effect, PcRgbSettings settings, IReadOnlyList<PcRgbDeviceDescriptor> devices)
    {
        if (!settings.Enabled) return false;
        if (_isUiPreviewActive && settings.MasterConfig.Effect == effect && !settings.MasterConfig.UseHardwareMode)
            return true;

        foreach (var d in devices)
        {
            var cfg = GetEffectiveConfig(d.Id);
            if (!cfg.UseHardwareMode && cfg.Effect == effect)
                return true;
        }
        return false;
    }

    private PcHardwareRgbAudit BuildQuickAudit(bool openRgbConnected, IReadOnlyList<string> usbAudit, int lampCount)
    {
        var install = _engineManager.DetectInstallation();
        var (mb, gpu, ram) = _telemetry.GetHardwareSummary();
        return new PcHardwareRgbAudit(
            MotherboardSummary: mb,
            GpuSummary: gpu,
            RamSummary: ram,
            DetectedUsbRgbControllers: usbAudit,
            OpenRgbInstalled: install.IsInstalled,
            OpenRgbRunning: install.IsRunning,
            OpenRgbServerConnected: openRgbConnected,
            OpenRgbExePath: install.ExePath,
            OpenRgbVersion: install.Version,
            WindowsDynamicLightingCount: lampCount,
            WindowsDynamicLightingEnabled: WindowsDynamicLightingBackend.IsDynamicLightingEnabledInWindows());
    }

    private static uint ScaleRange(uint min, uint max, int percent)
    {
        double t = Math.Clamp(percent / 100.0, 0.0, 1.0);
        if (max >= min)
            return (uint)Math.Round(min + (max - min) * t);
        // OpenRGB sometimes uses inverted ranges where speed_min > speed_max (e.g. slower = higher delay)
        return (uint)Math.Round(min - (min - max) * t);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _loopCts?.Cancel(); } catch { }
        try { _loopTask?.Wait(600); } catch { }
        _loopCts?.Dispose();
        _openRgbClient.Dispose();
        _lampArrayBackend.Dispose();
        _usbBackend.Dispose();
        _telemetry.Dispose();
        _scanLock.Dispose();
    }
}
