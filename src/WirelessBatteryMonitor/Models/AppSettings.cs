namespace WirelessBatteryMonitor.Models;

public enum AppLanguage
{
    Russian = 0,
    English = 1
}

public enum AppTheme
{
    System = 0,
    Light = 1,
    Dark = 2,
    MidnightOcean = 3,
    NebulaViolet = 4,
    EmeraldForest = 5,
    SunsetAmber = 6,
    SakuraGlass = 7,
    NordicFrost = 8
}

public enum TaskbarDisplayMode
{
    /// <summary>Icon + short device name + battery % (e.g., 🎮 DualShock 4 — 85%).</summary>
    IconNamePercent = 0,
    /// <summary>Icon + battery % only (e.g., 🎮 85%).</summary>
    IconPercent = 1,
    /// <summary>Minimal compact pills with colored dot + %.</summary>
    Compact = 2
}

public enum NetworkSpeedUnit
{
    BytesPerSecond = 0, // КБ/с, МБ/с
    BitsPerSecond = 1   // Кбит/с, Мбит/с
}

public sealed class DevicePreference
{
    public bool ShowInMainWindow { get; set; } = true;
    public bool ShowInTaskbar { get; set; } = true;
    public string LastKnownName { get; set; } = string.Empty;
    public DeviceType LastKnownType { get; set; } = DeviceType.Other;
}

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;

    // General & Windows integration
    public bool StartWithWindows { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool StartMinimized { get; set; } = false;
    public bool AutoDiscoverDevices { get; set; } = true;
    public int PollingIntervalSeconds { get; set; } = 15;

    // Taskbar widget
    public bool ShowTaskbarWidget { get; set; } = true;
    public TaskbarDisplayMode TaskbarDisplayMode { get; set; } = TaskbarDisplayMode.IconNamePercent;
    public int TaskbarMaxDevices { get; set; } = 4;
    public int TaskbarHorizontalOffset { get; set; } = 0;
    public bool TaskbarAutoHideOnFullscreen { get; set; } = true;
    public bool ShowNetworkSpeedInTaskbar { get; set; } = false;
    public NetworkSpeedUnit NetworkSpeedUnit { get; set; } = NetworkSpeedUnit.BytesPerSecond;
    public bool ShowAudioWidgetInTaskbar { get; set; } = true;

    // Updates (GitHub Releases)
    public bool AutoCheckUpdates { get; set; } = true;
    public string LastSeenAppVersion { get; set; } = string.Empty;

    // Quick Tools: QR Code & Floating Overlay Notes + Customizable Hotkeys
    public bool EnableRightClickQrMenu { get; set; } = true;
    public HotkeyBinding QrCodeHotkey { get; set; } = new() { Ctrl = true, Alt = true, VirtualKey = 0x51 }; // Ctrl + Alt + Q
    public HotkeyBinding QuickNoteHotkey { get; set; } = new() { Ctrl = true, Alt = true, VirtualKey = 0x4E }; // Ctrl + Alt + N
    public HotkeyBinding ToggleAllNotesHotkey { get; set; } = new() { Ctrl = true, Alt = true, VirtualKey = 0x48 }; // Ctrl + Alt + H

    // Appearance & macOS Tactile Motion
    public AppLanguage Language { get; set; } = AppLanguage.Russian;
    public AppTheme Theme { get; set; } = AppTheme.System;
    public bool MacOsAnimationsEnabled { get; set; } = true;
    public bool TactileSoundFeedback { get; set; } = true;
    public bool HideDisconnectedDevices { get; set; } = false;

    // Notifications
    public bool NotificationsEnabled { get; set; } = true;
    public int LowBatteryThreshold { get; set; } = 20;
    public int CriticalBatteryThreshold { get; set; } = 10;
    public bool NotifyOnCriticalBattery { get; set; } = true;
    public bool NotifyOnDeviceConnected { get; set; } = true;
    public bool NotifyOnDeviceDisconnected { get; set; } = true;

    // Per-device visibility preferences keyed by canonical device ID
    public Dictionary<string, DevicePreference> DevicePreferences { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Unified device profiles (DPI, RGB, key remaps, mouse settings)
    public List<UserProfile> Profiles { get; set; } = new();
    public string? ActiveProfileId { get; set; }
    public bool AutoApplyProfileOnConnect { get; set; } = true;

    // Optional Winter Desktop experience ("Зима на рабочем столе")
    public WinterDesktopSettings Winter { get; set; } = new();

    // Interactive animated Cat Cursor ("Кот-курсор")
    public CatCursorSettings CatCursor { get; set; } = new();

    // Universal PC RGB Lighting Studio ("RGB Подсветка ПК")
    public PcRgbSettings PcRgb { get; set; } = new();

    public void Normalize()
    {
        PollingIntervalSeconds = Math.Clamp(PollingIntervalSeconds, 5, 300);
        TaskbarMaxDevices = Math.Clamp(TaskbarMaxDevices, 1, 8);
        TaskbarHorizontalOffset = Math.Clamp(TaskbarHorizontalOffset, -1200, 1200);
        LowBatteryThreshold = Math.Clamp(LowBatteryThreshold, 5, 50);
        CriticalBatteryThreshold = Math.Clamp(CriticalBatteryThreshold, 3, Math.Min(25, LowBatteryThreshold));
        DevicePreferences ??= new Dictionary<string, DevicePreference>(StringComparer.OrdinalIgnoreCase);
        QrCodeHotkey ??= new HotkeyBinding { Ctrl = true, Alt = true, VirtualKey = 0x51 };
        QuickNoteHotkey ??= new HotkeyBinding { Ctrl = true, Alt = true, VirtualKey = 0x4E };
        ToggleAllNotesHotkey ??= new HotkeyBinding { Ctrl = true, Alt = true, VirtualKey = 0x48 };
        if (!Enum.IsDefined(Language))
            Language = AppLanguage.Russian;
        if (!Enum.IsDefined(typeof(AppTheme), Theme))
            Theme = AppTheme.System;
        Winter ??= new WinterDesktopSettings();
        CatCursor ??= new CatCursorSettings();
        CatCursor.Normalize();
        PcRgb ??= new PcRgbSettings();
        PcRgb.Normalize();
        Profiles ??= new List<UserProfile>();
        if (Profiles.Count == 0)
        {
            var defaultProfile = new UserProfile { Name = "Основной" };
            Profiles.Add(defaultProfile);
            ActiveProfileId = defaultProfile.Id;
        }
        else if (string.IsNullOrWhiteSpace(ActiveProfileId) || Profiles.All(p => !string.Equals(p.Id, ActiveProfileId, StringComparison.OrdinalIgnoreCase)))
        {
            ActiveProfileId = Profiles[0].Id;
        }
    }

    public UserProfile GetActiveProfile()
    {
        Normalize();
        return Profiles.First(p => string.Equals(p.Id, ActiveProfileId, StringComparison.OrdinalIgnoreCase));
    }

    public DevicePreference GetOrCreateDevicePreference(string deviceId, string? knownName = null, DeviceType? knownType = null)
    {
        if (!DevicePreferences.TryGetValue(deviceId, out var pref))
        {
            pref = new DevicePreference
            {
                ShowInMainWindow = true,
                ShowInTaskbar = true,
                LastKnownName = knownName ?? string.Empty,
                LastKnownType = knownType ?? DeviceType.Other
            };
            DevicePreferences[deviceId] = pref;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(knownName))
                pref.LastKnownName = knownName;
            if (knownType.HasValue && knownType.Value != DeviceType.Other)
                pref.LastKnownType = knownType.Value;
        }

        return pref;
    }
}
