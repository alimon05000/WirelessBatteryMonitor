namespace WirelessBatteryMonitor.Models;

public enum CatCursorVariant
{
    Black = 0,
    Orange = 1,
    White = 2
}

public enum CatCursorMode
{
    /// <summary>Replaces Windows arrow/hand with a tiny surgical hotspot dot while the animated cat lives at the pointer.</summary>
    ReplaceArrowWithDot = 0,
    /// <summary>Keeps normal Windows cursor intact and lets the animated cat follow closely as a companion.</summary>
    CompanionNearCursor = 1
}

/// <summary>
/// Persisted configuration for the interactive animated Cat Cursor ("Кот-курсор").
/// </summary>
public sealed class CatCursorSettings
{
    public bool Enabled { get; set; } = false;
    public CatCursorVariant Variant { get; set; } = CatCursorVariant.Black;
    public CatCursorMode Mode { get; set; } = CatCursorMode.ReplaceArrowWithDot;
    public double Scale { get; set; } = 1.0;
    public bool MeowOnVolumeChange { get; set; } = true;
    public bool ReactToShakes { get; set; } = true;
    public bool SleepWhenIdle { get; set; } = true;
    public bool AutoPauseInFullscreenGames { get; set; } = true;

    public void Normalize()
    {
        Scale = Math.Clamp(Scale, 0.65, 1.5);
        if (!Enum.IsDefined(typeof(CatCursorVariant), Variant))
            Variant = CatCursorVariant.Black;
        if (!Enum.IsDefined(typeof(CatCursorMode), Mode))
            Mode = CatCursorMode.ReplaceArrowWithDot;
    }
}
