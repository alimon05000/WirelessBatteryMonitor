namespace WirelessBatteryMonitor.Models;

/// <summary>
/// Hardware and OS-level control capabilities actually supported by a specific connected device.
/// Drives honest UI disclosure — no fake controls are shown for unsupported hardware features.
/// </summary>
public sealed class DeviceControlCapabilities
{
    public bool SupportsHardwareDpi { get; set; }
    public int MinDpi { get; set; } = 200;
    public int MaxDpi { get; set; } = 12000;
    public int DpiStep { get; set; } = 50;
    public List<int> DiscreteDpiValues { get; set; } = new();
    public int? CurrentHardwareDpi { get; set; }

    public bool SupportsHardwarePollingRate { get; set; }
    public List<int> SupportedPollingRatesHz { get; set; } = new();
    public int? CurrentPollingRateHz { get; set; }

    public bool SupportsWindowsPointer { get; set; }
    public bool SupportsMouseButtonRemap { get; set; }

    public bool SupportsKeyRemap { get; set; }
    public bool SupportsKeyboardRepeat { get; set; }

    public bool SupportsHardwareRgb { get; set; }
    public bool SupportsRgbEffects { get; set; }
    public string RgbBackendLabel { get; set; } = string.Empty;

    public bool SupportsGamepadRumble { get; set; }
    public bool SupportsXInputRumble { get; set; }
    public bool SupportsGamepadCalibration { get; set; }
    public bool SupportsPlayStationHardwareCalibration { get; set; }

    public string HardwareBackendName { get; set; } = string.Empty;

    public int ClampDpi(int dpi)
    {
        if (DiscreteDpiValues.Count > 0)
        {
            return DiscreteDpiValues.OrderBy(v => Math.Abs(v - dpi)).First();
        }

        int clamped = Math.Clamp(dpi, MinDpi, MaxDpi);
        if (DpiStep > 1)
        {
            int offset = clamped - MinDpi;
            int snapped = MinDpi + (int)Math.Round((double)offset / DpiStep) * DpiStep;
            return Math.Clamp(snapped, MinDpi, MaxDpi);
        }
        return clamped;
    }
}

/// <summary>
/// Represents a peripheral shown in the unified Device Studio (both wireless battery devices
/// and wired/USB keyboards, mice, gamepads, and LampArray RGB devices).
/// </summary>
public sealed class ConfigurableDevice
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DeviceType DeviceType { get; set; } = DeviceType.Other;
    public ConnectionType ConnectionType { get; set; } = ConnectionType.Unknown;
    public bool IsConnected { get; set; }
    public int? BatteryPercent { get; set; }
    public ushort? VendorId { get; set; }
    public ushort? ProductId { get; set; }
    public Guid? ContainerId { get; set; }
    public string? HidPath { get; set; }
    public byte? LogitechDeviceIndex { get; set; }
    public uint? XInputSlot { get; set; }
    public string? LampArrayDeviceId { get; set; }
    public DeviceControlCapabilities Capabilities { get; set; } = new();
}
