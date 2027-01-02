using WirelessBatteryMonitor.Localization;
using System.Runtime.InteropServices;
using Windows.Devices.Lights;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Providers;
using WirelessBatteryMonitor.Services.Providers.Parsers;

namespace WirelessBatteryMonitor.Services.DeviceControl;

/// <summary>
/// Unified device configurator &amp; named user profile orchestrator.
/// Combines wireless peripherals from DeviceMonitorService with wired USB keyboards/mice/gamepads
/// and Windows 11 LampArray RGB devices, probes real hardware capabilities, and applies named profiles.
/// </summary>
public sealed class DeviceControlService : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly DeviceMonitorService _monitorService;
    private readonly InputRemapService _remapService;
    private readonly LampArrayRgbBackend _lampBackend = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly Dictionary<string, DeviceControlCapabilities> _probedCapsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _lightbarKeeperCts = new();
    private Task? _lightbarKeeperTask;
    private IntPtr _lastLightbarForegroundHwnd = IntPtr.Zero;
    private long _lastLightbarReassertMs;
    private long _lastLightbarPathRepairMs;
    private readonly Queue<long> _lightbarBurstScheduleMs = new();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private List<ConfigurableDevice> _devices = new();
    private string _lastWirelessTopologySignature = string.Empty;
    private bool _disposed;

    public event EventHandler<IReadOnlyList<ConfigurableDevice>>? ConfigurableDevicesChanged;
    public event EventHandler<UserProfile>? ActiveProfileChanged;

    public IReadOnlyList<ConfigurableDevice> CurrentDevices => _devices.ToList();

    public UserProfile ActiveProfile => _settingsService.Current.GetActiveProfile();

    public IReadOnlyList<UserProfile> AllProfiles => _settingsService.Current.Profiles.ToList();

    public DeviceControlService(
        SettingsService settingsService,
        DeviceMonitorService monitorService,
        InputRemapService remapService)
    {
        _settingsService = settingsService;
        _monitorService = monitorService;
        _remapService = remapService;

        _monitorService.DevicesUpdated += OnWirelessDevicesUpdated;
        _monitorService.DeviceConnected += OnWirelessDeviceConnected;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await RefreshConfigurableDevicesAsync(ct);

        // Apply active profile hooks & auto-apply hardware settings on startup
        var profile = ActiveProfile;
        _remapService.ApplyProfileRemaps(profile);

        if (_settingsService.Current.AutoApplyProfileOnConnect)
        {
            await ApplyProfileToAllDevicesAsync(profile, ct);
        }

        // Start lightweight zero-hook anti-reset keeper for PlayStation DualShock 4 / DualSense lightbar colors in games
        _lightbarKeeperTask ??= Task.Run(() => RunGamepadLightbarKeeperAsync(_lightbarKeeperCts.Token));
    }

    public async Task RefreshConfigurableDevicesAsync(CancellationToken ct = default)
    {
        if (_disposed) return;
        await _refreshGate.WaitAsync(ct);

        try
        {
            var wirelessList = _monitorService.CurrentDevices;
            var hidDevices = await Task.Run(() => HidNative.GetCachedHidDevices(), ct);
            var lampDevices = await LampArrayRgbBackend.DiscoverAsync(ct);

            var result = new List<ConfigurableDevice>();
            var usedContainers = new HashSet<Guid>();
            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Add all wireless devices discovered by DeviceMonitorService (matching their HID/LampArray handles)
            foreach (var w in wirelessList)
            {
                var cd = new ConfigurableDevice
                {
                    Id = w.Id,
                    Name = w.Name,
                    DeviceType = w.DeviceType,
                    ConnectionType = w.ConnectionType,
                    IsConnected = w.IsConnected,
                    BatteryPercent = w.BatteryPercent,
                    VendorId = w.VendorId,
                    ProductId = w.ProductId,
                    ContainerId = w.ContainerId
                };

                if (w.ContainerId.HasValue && w.ContainerId != Guid.Empty)
                    usedContainers.Add(w.ContainerId.Value);

                AttachCapabilities(cd, hidDevices, lampDevices);
                await ProbeLiveHardwareCapabilitiesAsync(cd, ct);

                result.Add(cd);
                usedIds.Add(cd.Id);
            }

            // 2. Discover wired/USB keyboards, mice, and gamepads (e.g. Gaming Keyboard 258A:010C)
            //    so the user can configure ALL their peripherals in one unified place!
            var groupedHid = hidDevices
                .Where(d => d.VendorId != 0 && d.ProductId != 0 &&
                            d.UsagePage == 0x01 && d.Usage is 0x02 or 0x04 or 0x05 or 0x06)
                .GroupBy(d => d.ContainerId?.ToString("N") ?? $"{d.VendorId:x4}:{d.ProductId:x4}");

            foreach (var grp in groupedHid)
            {
                var first = grp.First();
                if (first.ContainerId.HasValue && usedContainers.Contains(first.ContainerId.Value))
                    continue;

                // Skip Logitech receivers already represented by their wireless paired slot(s)
                if (first.VendorId == LogitechHidppParser.LogitechVendorId &&
                    result.Any(r => r.ContainerId == first.ContainerId && r.Id.StartsWith("logitech:", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                // Determine primary device type across this USB container's HID collections
                bool hasKeyboard = grp.Any(x => x.Usage == 0x06);
                bool hasMouse = grp.Any(x => x.Usage == 0x02);
                bool hasGamepad = grp.Any(x => x.Usage is 0x04 or 0x05);

                string rawName = grp.Select(x => x.ProductName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
                                 ?? (hasKeyboard ? UiText.Get("USB Клавиатура") : hasMouse ? UiText.Get("USB Мышь") : UiText.Get("USB Геймпад"));

                if (DeviceClassifier.IsSystemOrAdapterName(rawName, first.InstanceId))
                    continue;

                DeviceType devType = hasGamepad ? DeviceType.Gamepad
                    : (hasKeyboard && !rawName.Contains("Mouse", StringComparison.OrdinalIgnoreCase) && !rawName.Contains("Receiver", StringComparison.OrdinalIgnoreCase))
                        ? DeviceType.Keyboard
                    : hasMouse ? DeviceType.Mouse
                    : DeviceClassifier.Classify(rawName, hidUsagePage: first.UsagePage, hidUsage: first.Usage, vendorId: first.VendorId, productId: first.ProductId);

                string id = first.VendorId == LogitechHidppParser.LogitechVendorId && first.ContainerId.HasValue
                    ? $"logitech:{first.ContainerId.Value:N}:slot1"
                    : first.ContainerId.HasValue
                        ? $"usb:{first.VendorId:x4}:{first.ProductId:x4}:{first.ContainerId.Value:N}"
                        : $"usb:{first.VendorId:x4}:{first.ProductId:x4}";

                if (!usedIds.Add(id))
                    continue;

                if (first.ContainerId.HasValue)
                    usedContainers.Add(first.ContainerId.Value);

                var cd = new ConfigurableDevice
                {
                    Id = id,
                    Name = rawName.Trim(),
                    DeviceType = devType,
                    ConnectionType = ConnectionType.WiredUsb,
                    IsConnected = true,
                    VendorId = first.VendorId,
                    ProductId = first.ProductId,
                    ContainerId = first.ContainerId
                };

                AttachCapabilities(cd, hidDevices, lampDevices);
                await ProbeLiveHardwareCapabilitiesAsync(cd, ct);
                result.Add(cd);
            }

            // 2b. Discover any active XInput 1.4 gamepads (Xbox BT / Xbox Wireless Adapter / USB / 8BitDo X-Input)
            //     that were not already paired to a ConfigurableDevice above
            var claimedXInputSlots = result
                .Where(d => d.XInputSlot.HasValue)
                .Select(d => d.XInputSlot!.Value)
                .ToHashSet();

            for (uint slot = 0; slot < 4; slot++)
            {
                if (claimedXInputSlots.Contains(slot))
                    continue;

                if (XInputNative.XInputGetState(slot, out _) != XInputNative.ERROR_SUCCESS)
                    continue;

                string id = $"xinput:{slot}";
                if (!usedIds.Add(id))
                    continue;

                bool isWired = XInputNative.XInputGetBatteryInformation(slot, XInputNative.BATTERY_DEVTYPE_GAMEPAD, out var batt) == XInputNative.ERROR_SUCCESS &&
                               batt.BatteryType == XInputNative.BATTERY_TYPE_WIRED;

                var cd = new ConfigurableDevice
                {
                    Id = id,
                    Name = slot == 0 ? UiText.Get("Xbox / XInput Геймпад") : UiText.Format("Xbox / XInput Геймпад #{0}", slot + 1),
                    DeviceType = DeviceType.Gamepad,
                    ConnectionType = isWired ? ConnectionType.WiredUsb : ConnectionType.XboxWireless,
                    IsConnected = true,
                    VendorId = 0x045E,
                    XInputSlot = slot
                };

                AttachCapabilities(cd, hidDevices, lampDevices);
                result.Add(cd);
            }

            // 3. Any standalone Windows 11 LampArray RGB devices not already linked by ContainerId
            foreach (var lamp in lampDevices)
            {
                if (lamp.ContainerId.HasValue && usedContainers.Contains(lamp.ContainerId.Value))
                    continue;

                string id = $"lamp:{lamp.DeviceId}";
                if (!usedIds.Add(id))
                    continue;

                var type = lamp.Kind switch
                {
                    LampArrayKind.Keyboard => DeviceType.Keyboard,
                    LampArrayKind.Mouse => DeviceType.Mouse,
                    LampArrayKind.GameController => DeviceType.Gamepad,
                    LampArrayKind.Wearable => DeviceType.Headphones,
                    _ => DeviceClassifier.Classify(lamp.Name)
                };

                var cd = new ConfigurableDevice
                {
                    Id = id,
                    Name = lamp.Name,
                    DeviceType = type,
                    ConnectionType = ConnectionType.WiredUsb,
                    IsConnected = true,
                    ContainerId = lamp.ContainerId,
                    LampArrayDeviceId = lamp.DeviceId,
                    Capabilities = new DeviceControlCapabilities
                    {
                        SupportsHardwareRgb = true,
                        SupportsRgbEffects = true,
                        RgbBackendLabel = "Windows Dynamic Lighting",
                        HardwareBackendName = "Windows Dynamic Lighting"
                    }
                };
                result.Add(cd);
            }

            result.Sort((a, b) =>
            {
                int c = b.IsConnected.CompareTo(a.IsConnected);
                if (c != 0) return c;
                int hw = (b.Capabilities.SupportsHardwareDpi || b.Capabilities.SupportsHardwareRgb || b.Capabilities.SupportsGamepadCalibration)
                    .CompareTo(a.Capabilities.SupportsHardwareDpi || a.Capabilities.SupportsHardwareRgb || a.Capabilities.SupportsGamepadCalibration);
                if (hw != 0) return hw;
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });

            _devices = result;
            ConfigurableDevicesChanged?.Invoke(this, CurrentDevices);
        }
        catch (OperationCanceledException)
        {
            // Ignore shutdown cancellation
        }
        catch (Exception ex)
        {
            LogService.Warn($"Configurable device refresh warning: {ex.Message}");
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private static void AttachCapabilities(
        ConfigurableDevice cd,
        List<HidNative.HidDeviceInfo> hidDevices,
        List<LampArrayRgbBackend.DiscoveredLampDevice> lampDevices)
    {
        var caps = cd.Capabilities;

        // Universal OS-level controls per device category
        if (cd.DeviceType == DeviceType.Mouse)
        {
            caps.SupportsWindowsPointer = true;
            caps.SupportsMouseButtonRemap = true;
        }
        else if (cd.DeviceType == DeviceType.Keyboard)
        {
            caps.SupportsKeyRemap = true;
            caps.SupportsKeyboardRepeat = true;
        }
        else if (cd.DeviceType == DeviceType.Gamepad)
        {
            caps.SupportsGamepadCalibration = true;

            // Resolve XInput slot from Id (e.g. "xinput:0") or matching connected XInput slot for non-Sony/Nintendo gamepads
            if (!cd.XInputSlot.HasValue && cd.Id.StartsWith("xinput:", StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(cd.Id["xinput:".Length..], out uint parsedSlot) && parsedSlot < 4)
            {
                cd.XInputSlot = parsedSlot;
            }

            // Match raw HID Gamepad/Joystick interface for live reading and exact VID/PID resolution
            var hidGamepad = FindMatchingHidGamepad(cd, hidDevices);
            if (hidGamepad is not null)
            {
                if (string.IsNullOrWhiteSpace(cd.HidPath))
                    cd.HidPath = hidGamepad.DevicePath;
                cd.VendorId ??= hidGamepad.VendorId;
                cd.ProductId ??= hidGamepad.ProductId;
                cd.ContainerId ??= hidGamepad.ContainerId;
            }

            bool isPlayStation = cd.VendorId.HasValue && cd.ProductId.HasValue &&
                                 (PlayStationReportParser.IsDualShock4(cd.VendorId.Value, cd.ProductId.Value) ||
                                  PlayStationReportParser.IsDualSense(cd.VendorId.Value, cd.ProductId.Value));
            bool isNintendo = cd.VendorId == 0x057E;

            // If this is an Xbox / X-Input gamepad (wireless BT, 2.4G adapter, or USB) without an explicit slot, probe live XInput slot 0
            if (!cd.XInputSlot.HasValue && !isPlayStation && !isNintendo &&
                (cd.VendorId == 0x045E ||
                 cd.ConnectionType == ConnectionType.XboxWireless ||
                 cd.Name.Contains("Xbox", StringComparison.OrdinalIgnoreCase) ||
                 cd.Name.Contains("XInput", StringComparison.OrdinalIgnoreCase) ||
                 cd.Name.Contains("8BitDo", StringComparison.OrdinalIgnoreCase)))
            {
                for (uint s = 0; s < 4; s++)
                {
                    if (XInputNative.XInputGetState(s, out _) == XInputNative.ERROR_SUCCESS)
                    {
                        cd.XInputSlot = s;
                        break;
                    }
                }
            }

            if (cd.XInputSlot.HasValue)
            {
                caps.SupportsGamepadRumble = true;
                caps.SupportsXInputRumble = true;
                if (string.IsNullOrEmpty(caps.HardwareBackendName))
                    caps.HardwareBackendName = "XInput / DirectInput";
            }
        }

        // Link Logitech HID++ 2.0 long interface (20-byte report) if applicable
        if (cd.VendorId == LogitechHidppParser.LogitechVendorId ||
            cd.Id.StartsWith("logitech:", StringComparison.OrdinalIgnoreCase))
        {
            var logiIface = hidDevices.FirstOrDefault(h =>
                h.VendorId == LogitechHidppParser.LogitechVendorId &&
                (h.UsagePage == 0xFF00 || h.UsagePage == 0xFF43) &&
                h.InputReportLength == 20 &&
                h.OutputReportLength == 20 &&
                (!cd.ContainerId.HasValue || h.ContainerId == cd.ContainerId));

            if (logiIface is not null)
            {
                cd.HidPath = logiIface.DevicePath;
                cd.LogitechDeviceIndex = ParseLogitechSlot(cd.Id) ?? 1;
            }
        }

        // Link PlayStation DualShock 4 / DualSense HID path
        if (cd.VendorId.HasValue && cd.ProductId.HasValue &&
            (PlayStationReportParser.IsDualShock4(cd.VendorId.Value, cd.ProductId.Value) ||
             PlayStationReportParser.IsDualSense(cd.VendorId.Value, cd.ProductId.Value)))
        {
            var psIface = hidDevices.FirstOrDefault(h =>
                h.VendorId == cd.VendorId && h.ProductId == cd.ProductId &&
                h.UsagePage == 0x01 && h.Usage is 0x04 or 0x05 &&
                (!cd.ContainerId.HasValue || h.ContainerId == cd.ContainerId));

            if (psIface is not null)
            {
                cd.HidPath = psIface.DevicePath;
            }

            caps.SupportsHardwareRgb = true;
            caps.SupportsRgbEffects = false;
            caps.RgbBackendLabel = PlayStationReportParser.IsDualSense(cd.VendorId.Value, cd.ProductId.Value)
                ? "DualSense Lightbar (HID)"
                : "DualShock 4 Lightbar (HID)";
            caps.SupportsGamepadRumble = true;
            caps.SupportsGamepadCalibration = true;
            caps.SupportsPlayStationHardwareCalibration = true;
            caps.HardwareBackendName = "PlayStation HID";
        }

        // Link Windows 11 Dynamic Lighting LampArray by ContainerId
        if (cd.ContainerId.HasValue)
        {
            var lamp = lampDevices.FirstOrDefault(l => l.ContainerId == cd.ContainerId);
            if (lamp is not null)
            {
                cd.LampArrayDeviceId = lamp.DeviceId;
                caps.SupportsHardwareRgb = true;
                caps.SupportsRgbEffects = true;
                caps.RgbBackendLabel = "Windows Dynamic Lighting";
                if (string.IsNullOrEmpty(caps.HardwareBackendName))
                    caps.HardwareBackendName = "Windows Dynamic Lighting";
            }
        }
    }

    private async Task ProbeLiveHardwareCapabilitiesAsync(ConfigurableDevice cd, CancellationToken ct)
    {
        if (!cd.IsConnected)
            return;

        if (!string.IsNullOrWhiteSpace(cd.HidPath) && cd.LogitechDeviceIndex.HasValue)
        {
            string cacheKey = $"{cd.Id}|{cd.HidPath}";
            if (_probedCapsCache.TryGetValue(cacheKey, out var cached))
            {
                CopyProbedLogitechCapabilities(cached, cd.Capabilities);
                return;
            }

            await LogitechHidppControlBackend.ProbeCapabilitiesAsync(cd, cd.HidPath, cd.LogitechDeviceIndex.Value, ct);
            if (cd.Capabilities.SupportsHardwareDpi || cd.Capabilities.SupportsHardwarePollingRate || cd.Capabilities.SupportsHardwareRgb)
            {
                _probedCapsCache[cacheKey] = SnapshotLogitechCapabilities(cd.Capabilities);
            }
        }
    }

    private static DeviceControlCapabilities SnapshotLogitechCapabilities(DeviceControlCapabilities src) => new()
    {
        SupportsHardwareDpi = src.SupportsHardwareDpi,
        MinDpi = src.MinDpi,
        MaxDpi = src.MaxDpi,
        DpiStep = src.DpiStep,
        DiscreteDpiValues = new List<int>(src.DiscreteDpiValues),
        CurrentHardwareDpi = src.CurrentHardwareDpi,
        SupportsHardwarePollingRate = src.SupportsHardwarePollingRate,
        SupportedPollingRatesHz = new List<int>(src.SupportedPollingRatesHz),
        CurrentPollingRateHz = src.CurrentPollingRateHz,
        SupportsHardwareRgb = src.SupportsHardwareRgb,
        SupportsRgbEffects = src.SupportsRgbEffects,
        RgbBackendLabel = src.RgbBackendLabel,
        HardwareBackendName = src.HardwareBackendName
    };

    private static void CopyProbedLogitechCapabilities(DeviceControlCapabilities src, DeviceControlCapabilities dst)
    {
        dst.SupportsHardwareDpi = src.SupportsHardwareDpi;
        dst.MinDpi = src.MinDpi;
        dst.MaxDpi = src.MaxDpi;
        dst.DpiStep = src.DpiStep;
        dst.DiscreteDpiValues = new List<int>(src.DiscreteDpiValues);
        dst.CurrentHardwareDpi = src.CurrentHardwareDpi;
        dst.SupportsHardwarePollingRate = src.SupportsHardwarePollingRate;
        dst.SupportedPollingRatesHz = new List<int>(src.SupportedPollingRatesHz);
        dst.CurrentPollingRateHz = src.CurrentPollingRateHz;
        if (src.SupportsHardwareRgb)
        {
            dst.SupportsHardwareRgb = true;
            dst.SupportsRgbEffects = src.SupportsRgbEffects;
            dst.RgbBackendLabel = src.RgbBackendLabel;
        }
        if (!string.IsNullOrEmpty(src.HardwareBackendName))
            dst.HardwareBackendName = src.HardwareBackendName;
    }

    // === Profile CRUD & Instant Switching ===

    public UserProfile CreateProfile(string name, UserProfile? cloneFrom = null)
    {
        var clean = string.IsNullOrWhiteSpace(name) ? UiText.Format("Профиль {0}", _settingsService.Current.Profiles.Count + 1) : name.Trim();
        var profile = cloneFrom is not null
            ? cloneFrom.DuplicateWithName(clean)
            : new UserProfile { Name = clean };

        _settingsService.Update(s =>
        {
            s.Profiles.Add(profile);
            s.ActiveProfileId = profile.Id;
        });

        ActiveProfileChanged?.Invoke(this, profile);
        _ = ApplyProfileToAllDevicesAsync(profile);
        return profile;
    }

    public void RenameProfile(string profileId, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return;
        _settingsService.Update(s =>
        {
            var p = s.Profiles.FirstOrDefault(x => string.Equals(x.Id, profileId, StringComparison.OrdinalIgnoreCase));
            if (p is not null) p.Name = newName.Trim();
        });
        ActiveProfileChanged?.Invoke(this, ActiveProfile);
    }

    public bool DeleteProfile(string profileId)
    {
        if (_settingsService.Current.Profiles.Count <= 1)
            return false;

        _settingsService.Update(s =>
        {
            s.Profiles.RemoveAll(x => string.Equals(x.Id, profileId, StringComparison.OrdinalIgnoreCase));
            s.Normalize();
        });

        var next = ActiveProfile;
        ActiveProfileChanged?.Invoke(this, next);
        _ = ApplyProfileToAllDevicesAsync(next);
        return true;
    }

    public async Task<string> SwitchActiveProfileAsync(string profileId, CancellationToken ct = default)
    {
        UserProfile? target = null;
        _settingsService.Update(s =>
        {
            var found = s.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
            if (found is not null)
            {
                s.ActiveProfileId = found.Id;
                target = found;
            }
        });

        target ??= ActiveProfile;
        ActiveProfileChanged?.Invoke(this, target);
        return await ApplyProfileToAllDevicesAsync(target, ct);
    }

    public async Task<string> ApplyProfileToAllDevicesAsync(UserProfile profile, CancellationToken ct = default)
    {
        // Always update low-level keyboard/mouse remap hooks instantaneously
        _remapService.ApplyProfileRemaps(profile);

        var notes = new List<string>();
        foreach (var dev in _devices.Where(d => d.IsConnected))
        {
            if (!profile.DeviceConfigs.TryGetValue(dev.Id, out var cfg))
                continue;

            var (ok, msg) = await ApplyDeviceConfigInternalAsync(dev, cfg, ct);
            if (ok && !string.IsNullOrWhiteSpace(msg))
                notes.Add($"{dev.Name}: {msg}");
        }

        return notes.Count > 0
            ? UiText.Format("Профиль «{0}» применён ({1} устр.)", profile.Name, notes.Count)
            : UiText.Format("Профиль «{0}» активирован", profile.Name);
    }

    public async Task<(bool Success, string Message)> ApplySingleDeviceConfigAsync(
        ConfigurableDevice device,
        DeviceConfigSettings config,
        CancellationToken ct = default)
    {
        // Save config into active profile immediately
        _settingsService.Update(s =>
        {
            var active = s.GetActiveProfile();
            active.DeviceConfigs[device.Id] = config.Clone();
        });

        // Update hooks immediately
        _remapService.ApplyProfileRemaps(ActiveProfile);

        return await ApplyDeviceConfigInternalAsync(device, config, ct);
    }

    public async Task<bool> TestGamepadRumbleAsync(ConfigurableDevice device, CancellationToken ct = default)
    {
        if (device.Capabilities.SupportsPlayStationHardwareCalibration && !string.IsNullOrWhiteSpace(device.HidPath))
        {
            ActiveProfile.DeviceConfigs.TryGetValue(device.Id, out var cfg);
            return await PlayStationControlBackend.TestRumbleAsync(device, cfg, ct);
        }

        if (device.XInputSlot.HasValue)
        {
            return await TestXInputRumbleAsync(device.XInputSlot.Value, ct);
        }

        // Fallback: if generic XInput pad is connected on slot 0
        if (device.DeviceType == DeviceType.Gamepad &&
            XInputNative.XInputGetState(0, out _) == XInputNative.ERROR_SUCCESS)
        {
            return await TestXInputRumbleAsync(0, ct);
        }

        return false;
    }

    private static async Task<bool> TestXInputRumbleAsync(uint slot, CancellationToken ct)
    {
        try
        {
            var vib = new XInputNative.XINPUT_VIBRATION
            {
                wLeftMotorSpeed = 36000,
                wRightMotorSpeed = 28000
            };

            if (XInputNative.XInputSetState(slot, ref vib) != XInputNative.ERROR_SUCCESS)
                return false;

            await Task.Delay(340, ct);

            vib.wLeftMotorSpeed = 0;
            vib.wRightMotorSpeed = 0;
            XInputNative.XInputSetState(slot, ref vib);
            return true;
        }
        catch (OperationCanceledException)
        {
            var off = new XInputNative.XINPUT_VIBRATION();
            XInputNative.XInputSetState(slot, ref off);
            return false;
        }
        catch (Exception ex)
        {
            LogService.Warn($"XInput rumble test warning: {ex.Message}");
            return false;
        }
    }

    private static HidNative.HidDeviceInfo? FindMatchingHidGamepad(
        ConfigurableDevice cd,
        List<HidNative.HidDeviceInfo> hidDevices)
    {
        var gamepads = hidDevices
            .Where(h => h.UsagePage == 0x01 && h.Usage is 0x04 or 0x05)
            .ToList();

        if (gamepads.Count == 0)
            return null;

        if (cd.ContainerId.HasValue && cd.ContainerId != Guid.Empty)
        {
            var byContainer = gamepads.FirstOrDefault(h => h.ContainerId == cd.ContainerId);
            if (byContainer is not null)
                return byContainer;
        }

        if (cd.VendorId.HasValue && cd.ProductId.HasValue)
        {
            var byVidPid = gamepads.FirstOrDefault(h => h.VendorId == cd.VendorId && h.ProductId == cd.ProductId);
            if (byVidPid is not null)
                return byVidPid;
        }

        if (cd.VendorId.HasValue)
        {
            var byVid = gamepads.FirstOrDefault(h => h.VendorId == cd.VendorId);
            if (byVid is not null)
                return byVid;
        }

        return null;
    }

    private async Task<(bool Success, string Message)> ApplyDeviceConfigInternalAsync(
        ConfigurableDevice device,
        DeviceConfigSettings config,
        CancellationToken ct)
    {
        var messages = new List<string>();
        bool anySuccess = false;

        // 1. Logitech HID++ 2.0 real hardware DPI / Polling Rate / RGB
        if (device.IsConnected && !string.IsNullOrWhiteSpace(device.HidPath) && device.LogitechDeviceIndex.HasValue)
        {
            if (config.Dpi.HasValue || config.PollingRateHz.HasValue || config.RgbConfigured)
            {
                var (ok, msg) = await LogitechHidppControlBackend.ApplyAsync(
                    device.HidPath, device.LogitechDeviceIndex.Value, device.Capabilities, config, ct);
                if (ok)
                {
                    anySuccess = true;
                    messages.Add(msg);
                }
            }
        }

        // 2. PlayStation DualShock 4 / DualSense real hardware Lightbar RGB
        if (device.IsConnected && device.Capabilities.SupportsPlayStationHardwareCalibration && config.RgbConfigured)
        {
            var (ok, msg) = await PlayStationControlBackend.ApplyLightbarAsync(device, config, ct);
            if (ok)
            {
                anySuccess = true;
                messages.Add(msg);
            }
        }

        // 2b. Universal Gamepad DirectInput System Calibration (Wireless BT / 2.4G / Wired USB)
        if (device.Capabilities.SupportsGamepadCalibration &&
            config.GamepadCalibration is { ApplyToWindowsDirectInput: true } gpCal &&
            (gpCal.LeftStick.IsCalibrated || gpCal.RightStick.IsCalibrated) &&
            device.VendorId.HasValue && device.ProductId.HasValue)
        {
            var axisMap = DirectInputAxisMap.ForDevice(device.VendorId, device.ProductId);
            var (ok, _) = WindowsDirectInputCalibrator.ApplySystemCalibration(
                device.VendorId.Value,
                device.ProductId.Value,
                gpCal,
                axisMap);
            if (ok)
            {
                anySuccess = true;
                messages.Add(UiText.Get("Калибровка стиков применена"));
            }
        }

        // 3. Windows 11 Dynamic Lighting LampArray RGB
        if (device.IsConnected && !string.IsNullOrWhiteSpace(device.LampArrayDeviceId) && config.RgbConfigured)
        {
            var (ok, msg) = await _lampBackend.ApplyAsync(device.LampArrayDeviceId, config, ct);
            if (ok)
            {
                anySuccess = true;
                messages.Add(msg);
            }
        }

        // 4. Universal Windows pointer settings (works on EVERY mouse!)
        if (device.Capabilities.SupportsWindowsPointer &&
            (config.WindowsPointerSpeed.HasValue || config.EnhancePointerPrecision.HasValue ||
             config.ScrollLines.HasValue || config.SwapMouseButtons.HasValue))
        {
            if (WindowsInputSettingsBackend.ApplyMouseSettings(config))
            {
                anySuccess = true;
                messages.Add(UiText.Get("Параметры указателя Windows применены"));
            }
        }

        // 5. Universal Windows keyboard repeat rate/delay
        if (device.Capabilities.SupportsKeyboardRepeat &&
            (config.KeyRepeatSpeed.HasValue || config.KeyRepeatDelay.HasValue))
        {
            if (WindowsInputSettingsBackend.ApplyKeyboardSettings(config))
            {
                anySuccess = true;
                messages.Add(UiText.Get("Параметры клавиатуры применены"));
            }
        }

        if (config.KeyRemaps.Any(r => r.IsEnabled) || config.MouseButtonRemaps.Any(r => r.IsEnabled))
        {
            anySuccess = true;
            messages.Add(UiText.Get("Переназначения активны"));
        }

        return anySuccess
            ? (true, string.Join(" • ", messages))
            : (true, UiText.Get("Настройки сохранены в профиль"));
    }

    private static byte? ParseLogitechSlot(string id)
    {
        int idx = id.LastIndexOf("slot", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0 && byte.TryParse(id[(idx + 4)..], out byte slot))
            return slot;
        return null;
    }

    private void OnWirelessDevicesUpdated(object? sender, IReadOnlyList<WirelessDevice> devices)
    {
        // Only rebuild configurable devices & probe hardware when the set of connected devices actually changes —
        // NEVER hammer USB/Logitech mice or rebuild DeviceControl UI on routine battery percentage updates!
        string sig = string.Join("|", devices
            .OrderBy(d => d.Id, StringComparer.OrdinalIgnoreCase)
            .Select(d => $"{d.Id}:{(d.IsConnected ? 1 : 0)}"));

        if (string.Equals(sig, _lastWirelessTopologySignature, StringComparison.Ordinal))
            return;

        _lastWirelessTopologySignature = sig;
        _ = RefreshConfigurableDevicesAsync();
    }

    private void OnWirelessDeviceConnected(object? sender, WirelessDevice device)
    {
        if (!_settingsService.Current.AutoApplyProfileOnConnect)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500);
                await RefreshConfigurableDevicesAsync();
                var target = _devices.FirstOrDefault(d => string.Equals(d.Id, device.Id, StringComparison.OrdinalIgnoreCase));
                if (target is not null && ActiveProfile.DeviceConfigs.TryGetValue(target.Id, out var cfg))
                {
                    await ApplyDeviceConfigInternalAsync(target, cfg, CancellationToken.None);
                }
            }
            catch { }
        });
    }

    private async Task RunGamepadLightbarKeeperAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var profile = ActiveProfile;
                var targets = _devices
                    .Where(d => d.IsConnected &&
                                d.Capabilities.SupportsPlayStationHardwareCalibration &&
                                profile.DeviceConfigs.TryGetValue(d.Id, out var cfg) &&
                                cfg.RgbConfigured &&
                                cfg.LockRgbInGames)
                    .Select(d => (Device: d, Config: profile.DeviceConfigs[d.Id]))
                    .ToList();

                if (targets.Count == 0)
                {
                    _lightbarBurstScheduleMs.Clear();
                    await Task.Delay(2500, ct);
                    continue;
                }

                long now = Environment.TickCount64;
                IntPtr fg = GetForegroundWindow();

                // Detect window/game launch or Alt-Tab focus switch:
                // games and Steam Input commonly initialize DualSense/DS4 0.3s-7s after focus!
                if (fg != IntPtr.Zero && fg != _lastLightbarForegroundHwnd)
                {
                    _lastLightbarForegroundHwnd = fg;
                    _lightbarBurstScheduleMs.Clear();
                    _lightbarBurstScheduleMs.Enqueue(now + 350);
                    _lightbarBurstScheduleMs.Enqueue(now + 1500);
                    _lightbarBurstScheduleMs.Enqueue(now + 3500);
                    _lightbarBurstScheduleMs.Enqueue(now + 7000);
                }

                bool dueBurst = _lightbarBurstScheduleMs.Count > 0 && now >= _lightbarBurstScheduleMs.Peek();
                bool duePeriodic = (now - _lastLightbarReassertMs) >= 2000;

                if (dueBurst)
                {
                    while (_lightbarBurstScheduleMs.Count > 0 && now >= _lightbarBurstScheduleMs.Peek())
                        _lightbarBurstScheduleMs.Dequeue();
                }

                if (dueBurst || duePeriodic)
                {
                    _lastLightbarReassertMs = now;
                    foreach (var (dev, cfg) in targets)
                    {
                        if (ct.IsCancellationRequested) break;

                        bool ok = await PlayStationControlBackend.ReassertLightbarSilentAsync(dev, cfg, ct);
                        if (!ok && (now - _lastLightbarPathRepairMs) >= 10_000 && dev.VendorId.HasValue && dev.ProductId.HasValue)
                        {
                            _lastLightbarPathRepairMs = now;
                            var freshHid = HidNative.EnumerateHidDevices();
                            var psIface = freshHid.FirstOrDefault(h =>
                                h.VendorId == dev.VendorId && h.ProductId == dev.ProductId &&
                                h.UsagePage == 0x01 && h.Usage is 0x04 or 0x05 &&
                                (!dev.ContainerId.HasValue || h.ContainerId == dev.ContainerId));
                            if (psIface is not null)
                            {
                                dev.HidPath = psIface.DevicePath;
                                await PlayStationControlBackend.ReassertLightbarSilentAsync(dev, cfg, ct);
                            }
                        }
                    }
                }

                await Task.Delay(450, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LogService.Warn($"Gamepad lightbar keeper warning: {ex.Message}");
                try { await Task.Delay(2000, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _lightbarKeeperCts.Cancel(); } catch { }
        _lightbarKeeperCts.Dispose();
        _monitorService.DevicesUpdated -= OnWirelessDevicesUpdated;
        _monitorService.DeviceConnected -= OnWirelessDeviceConnected;
        _lampBackend.Dispose();
        _refreshGate.Dispose();
    }
}
