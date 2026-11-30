namespace WirelessBatteryMonitor.Models;

public enum RgbEffectMode
{
    Static = 0,
    Breathing = 1,
    ColorCycle = 2,
    Off = 3
}

public enum RemapActionKind
{
    Key = 0,
    Disable = 1,
    VolumeUp = 2,
    VolumeDown = 3,
    VolumeMute = 4,
    PlayPause = 5,
    NextTrack = 6,
    PrevTrack = 7,
    Copy = 8,
    Paste = 9
}

public enum MouseRemapSource
{
    XButton1 = 0,     // Side button Back
    XButton2 = 1,     // Side button Forward
    MiddleButton = 2  // Scroll wheel click
}

public sealed class KeyRemapRule
{
    public int SourceVirtualKey { get; set; }
    public RemapActionKind ActionKind { get; set; } = RemapActionKind.Key;
    public int TargetVirtualKey { get; set; }
    public bool IsEnabled { get; set; } = true;

    public KeyRemapRule Clone() => (KeyRemapRule)MemberwiseClone();
}

public sealed class MouseButtonRemap
{
    public MouseRemapSource SourceButton { get; set; } = MouseRemapSource.XButton1;
    public RemapActionKind ActionKind { get; set; } = RemapActionKind.Key;
    public int TargetVirtualKey { get; set; }
    public bool IsEnabled { get; set; } = true;

    public MouseButtonRemap Clone() => (MouseButtonRemap)MemberwiseClone();
}

/// <summary>
/// Per-device tunable configuration saved inside a named UserProfile.
/// Only explicitly set values are applied when switching profiles.
/// </summary>
public sealed class DeviceConfigSettings
{
    // Mouse hardware & Windows pointer settings
    public int? Dpi { get; set; }
    public int? PollingRateHz { get; set; }
    public int? WindowsPointerSpeed { get; set; }
    public bool? EnhancePointerPrecision { get; set; }
    public int? ScrollLines { get; set; }
    public bool? SwapMouseButtons { get; set; }
    public List<MouseButtonRemap> MouseButtonRemaps { get; set; } = new();

    // Keyboard settings
    public int? KeyRepeatSpeed { get; set; }
    public int? KeyRepeatDelay { get; set; }
    public List<KeyRemapRule> KeyRemaps { get; set; } = new();

    // RGB / Lightbar settings (Logitech HID++ 0x8070/0x8071, Windows 11 LampArray, PlayStation DualShock 4 / DualSense)
    public bool RgbConfigured { get; set; }
    public RgbEffectMode RgbMode { get; set; } = RgbEffectMode.Static;
    public string RgbColorHex { get; set; } = "#00A8FF";
    public int RgbBrightness { get; set; } = 100;
    public int RgbSpeed { get; set; } = 50;

    public DeviceConfigSettings Clone()
    {
        return new DeviceConfigSettings
        {
            Dpi = Dpi,
            PollingRateHz = PollingRateHz,
            WindowsPointerSpeed = WindowsPointerSpeed,
            EnhancePointerPrecision = EnhancePointerPrecision,
            ScrollLines = ScrollLines,
            SwapMouseButtons = SwapMouseButtons,
            MouseButtonRemaps = MouseButtonRemaps.Select(m => m.Clone()).ToList(),
            KeyRepeatSpeed = KeyRepeatSpeed,
            KeyRepeatDelay = KeyRepeatDelay,
            KeyRemaps = KeyRemaps.Select(k => k.Clone()).ToList(),
            RgbConfigured = RgbConfigured,
            RgbMode = RgbMode,
            RgbColorHex = RgbColorHex,
            RgbBrightness = RgbBrightness,
            RgbSpeed = RgbSpeed
        };
    }
}

/// <summary>
/// Named user profile (e.g. "Player 1", "Brother", "Work") holding independent settings for every device.
/// </summary>
public sealed class UserProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Основной";
    public Dictionary<string, DeviceConfigSettings> DeviceConfigs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public override string ToString() => Name;

    public DeviceConfigSettings GetOrCreateDeviceConfig(string deviceId)
    {
        if (!DeviceConfigs.TryGetValue(deviceId, out var cfg))
        {
            cfg = new DeviceConfigSettings();
            DeviceConfigs[deviceId] = cfg;
        }
        return cfg;
    }

    public UserProfile DuplicateWithName(string newName)
    {
        var copy = new UserProfile
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = newName
        };
        foreach (var (k, v) in DeviceConfigs)
        {
            copy.DeviceConfigs[k] = v.Clone();
        }
        return copy;
    }
}
