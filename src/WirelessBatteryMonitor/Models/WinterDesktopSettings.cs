namespace WirelessBatteryMonitor.Models;

public enum SnowIntensity
{
    Light = 0,
    Medium = 1,
    Blizzard = 2
}

public enum GarlandMode
{
    Twinkle = 0,
    Wave = 1,
    WarmGlow = 2
}

public enum SnowplowVehicle
{
    Tractor = 0,
    RetroTractor = 1,
    Snowmobile = 2,
    Penguin = 3,
    CustomImage = 4
}

public enum WinterWallpaperScene
{
    None = 0,
    CabinInForest = 1,
    WinterPorch = 2
}

public enum WinterWallpaperLayerMode
{
    Auto = 0,
    BehindAllWindows = 1,
    BehindDesktopIcons = 2
}

public enum WinterCursorTool
{
    Mitten = 0,
    Snowball = 1,
    Shovel = 2
}

/// <summary>
/// Optional Winter Desktop experience ("Зима на рабочем столе"):
/// falling snow accumulating on real windows &amp; taskbar, Mitten/Shovel cursor sweeping,
/// rollable stackable snowballs -> snowmen, festive window garlands, 5 snowplow cleaners
/// (including custom photo with auto BG removal), and non-destructive live winter wallpaper scenes.
/// Disabled by default; zero overhead when off.
/// </summary>
public sealed class WinterDesktopSettings
{
    public bool Enabled { get; set; }
    public SnowIntensity Intensity { get; set; } = SnowIntensity.Medium;
    public bool AccumulateOnWindows { get; set; } = true;
    public bool CursorSweepEnabled { get; set; } = true;
    public WinterCursorTool CursorTool { get; set; } = WinterCursorTool.Mitten;
    public bool RedWinterCursor { get; set; }
    public bool ShowWinterToolbar { get; set; } = true;
    public bool EnableGarlands { get; set; } = true;
    public GarlandMode GarlandStyle { get; set; } = GarlandMode.Twinkle;
    public bool EnableSnowplow { get; set; } = true;
    public SnowplowVehicle PlowVehicle { get; set; } = SnowplowVehicle.Tractor;
    public string? CustomPlowImagePath { get; set; }
    public bool RemoveCustomImageBackground { get; set; } = true;
    public WinterWallpaperScene WallpaperScene { get; set; } = WinterWallpaperScene.None;
    public WinterWallpaperLayerMode WallpaperLayerMode { get; set; } = WinterWallpaperLayerMode.Auto;
    public bool PauseInFullscreen { get; set; } = true;

    public WinterDesktopSettings Clone() => (WinterDesktopSettings)MemberwiseClone();
}
