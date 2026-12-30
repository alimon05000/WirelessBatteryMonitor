using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.Tools;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public class CatCursorAndThemesTests
{
    [Theory]
    [InlineData(AppTheme.System, true, "DarkTheme.xaml", true)]
    [InlineData(AppTheme.System, false, "LightTheme.xaml", false)]
    [InlineData(AppTheme.Dark, false, "DarkTheme.xaml", true)]
    [InlineData(AppTheme.Light, true, "LightTheme.xaml", false)]
    [InlineData(AppTheme.MidnightOcean, false, "MidnightOceanTheme.xaml", true)]
    [InlineData(AppTheme.NebulaViolet, false, "NebulaVioletTheme.xaml", true)]
    [InlineData(AppTheme.EmeraldForest, false, "EmeraldForestTheme.xaml", true)]
    [InlineData(AppTheme.SunsetAmber, false, "SunsetAmberTheme.xaml", true)]
    [InlineData(AppTheme.SakuraGlass, true, "SakuraGlassTheme.xaml", false)]
    [InlineData(AppTheme.NordicFrost, true, "NordicFrostTheme.xaml", false)]
    public void ThemeService_ResolvesAllNineLiquidGlassThemesAccurately(
        AppTheme theme, bool winDark, string expectedFile, bool expectedDark)
    {
        Assert.Equal(expectedFile, ThemeService.ResolveThemeFileName(theme, winDark));
        Assert.Equal(expectedDark, ThemeService.IsDarkPalette(theme, winDark));
    }

    [Fact]
    public void CatCursorEngine_HandlesAllInteractiveStates()
    {
        var engine = new CatCursorEngine();
        var cfg = new CatCursorSettings
        {
            Enabled = true,
            ReactToShakes = true,
            SleepWhenIdle = true,
            MeowOnVolumeChange = true
        };

        // Initialize baseline position
        engine.Update(0.016, 100, 100, false, false, false, 0, false, cfg);

        // 1. Slow movement -> Walk
        for (int i = 1; i <= 5; i++)
            engine.Update(0.016, 100 + i * 4, 100, false, false, false, 0, false, cfg);
        Assert.Equal(CatAnimationState.Walk, engine.State);

        // 2. Fast movement -> Run
        for (int i = 1; i <= 5; i++)
            engine.Update(0.016, 120 + i * 25, 100, false, false, false, 0, false, cfg);
        Assert.Equal(CatAnimationState.Run, engine.State);

        // 3. Left / Right / Middle clicks -> LeftPaw / RightPaw / BothPaws
        engine.Update(0.016, 245, 100, true, false, false, 0, false, cfg);
        Assert.Equal(CatAnimationState.LeftPaw, engine.State);

        // Expire LeftPaw then drag while holding left button -> DragStretch
        for (int i = 0; i < 30; i++)
            engine.Update(0.016, 245 + i * 2, 100, true, false, false, 0, false, cfg);
        Assert.Equal(CatAnimationState.DragStretch, engine.State);

        // Release and right-click -> RightPaw
        engine.Update(0.016, 305, 100, false, false, false, 0, false, cfg);
        engine.Update(0.016, 305, 100, false, true, false, 0, false, cfg);
        Assert.Equal(CatAnimationState.RightPaw, engine.State);

        // Middle click -> BothPaws
        engine.Update(0.016, 305, 100, false, false, true, 0, false, cfg);
        Assert.Equal(CatAnimationState.BothPaws, engine.State);

        // 4. Scroll wheel -> Roll
        engine.Update(0.016, 305, 100, false, false, false, 120, false, cfg);
        Assert.Equal(CatAnimationState.Roll, engine.State);
        Assert.True(Math.Abs(engine.RollAngle) > 0.1);

        // 5. Volume change -> Meow
        engine.TriggerMeow();
        engine.Update(0.016, 305, 100, false, false, false, 0, false, cfg);
        Assert.Equal(CatAnimationState.Meow, engine.State);

        // 6. Idle -> Sit -> Sleep -> WakeUp
        for (int i = 0; i < 130; i++)
            engine.Update(0.05, 305, 100, false, false, false, 0, false, cfg);
        Assert.Equal(CatAnimationState.Sit, engine.State);

        for (int i = 0; i < 130; i++)
            engine.Update(0.05, 305, 100, false, false, false, 0, false, cfg);
        Assert.Equal(CatAnimationState.Sleep, engine.State);

        // Start moving after sleep -> WakeUp
        engine.Update(0.016, 318, 100, false, false, false, 0, false, cfg);
        Assert.Equal(CatAnimationState.WakeUp, engine.State);
    }

    [Fact]
    public void CatCursorEngine_DetectsGentleShakePurrAndHardShakeDizzyFlop()
    {
        var cfg = new CatCursorSettings { Enabled = true, ReactToShakes = true };

        // Gentle back-and-forth wiggle -> Purr
        var gentle = new CatCursorEngine();
        double x = 300;
        gentle.Update(0.02, x, 200, false, false, false, 0, false, cfg);
        for (int i = 0; i < 8; i++)
        {
            x += (i % 2 == 0) ? 10 : -10; // ~500 px/s reversals
            gentle.Update(0.02, x, 200, false, false, false, 0, false, cfg);
        }
        Assert.Equal(CatAnimationState.Purr, gentle.State);

        // Vigorous rapid shake -> DizzyFlop
        var hard = new CatCursorEngine();
        x = 300;
        hard.Update(0.016, x, 200, false, false, false, 0, false, cfg);
        for (int i = 0; i < 10; i++)
        {
            x += (i % 2 == 0) ? 45 : -45; // ~2800 px/s reversals
            hard.Update(0.016, x, 200, false, false, false, 0, false, cfg);
        }
        Assert.Equal(CatAnimationState.DizzyFlop, hard.State);
    }

    [Fact]
    public void CatCursorPrecisionDotAndHapticWav_GenerateValidAssets()
    {
        using var bmp = CatCursorService.RenderPrecisionDotBitmap(32);
        Assert.Equal(32, bmp.Width);
        Assert.Equal(32, bmp.Height);
        // Center pixel must be visible (alpha > 150)
        Assert.True(bmp.GetPixel(16, 16).A > 150);

        byte[] wav = TactileFeedbackPlayer.SynthesizeHapticWav(215, 1080, 11, 0.13);
        Assert.True(wav.Length > 44);
        Assert.Equal((byte)'R', wav[0]);
        Assert.Equal((byte)'I', wav[1]);
        Assert.Equal((byte)'F', wav[2]);
        Assert.Equal((byte)'F', wav[3]);
        Assert.Equal((byte)'W', wav[8]);
        Assert.Equal((byte)'A', wav[9]);
        Assert.Equal((byte)'V', wav[10]);
        Assert.Equal((byte)'E', wav[11]);
    }

    [Fact]
    public void ExtendedMouseSettings_ClonePreservesAllFields()
    {
        var original = new DeviceConfigSettings
        {
            WindowsPointerSpeed = 10,
            EnhancePointerPrecision = false,
            ScrollLines = 4,
            ScrollChars = 5,
            ScrollInactiveWindows = true,
            SwapMouseButtons = false,
            DoubleClickTimeMs = 350,
            MouseHoverTimeMs = 250,
            SnapToDefaultButton = true,
            MouseSonar = true,
            MouseVanish = true,
            MouseClickLock = false,
            MouseTrails = 3
        };

        var copy = original.Clone();
        Assert.Equal(5, copy.ScrollChars);
        Assert.True(copy.ScrollInactiveWindows);
        Assert.Equal(350, copy.DoubleClickTimeMs);
        Assert.Equal(250, copy.MouseHoverTimeMs);
        Assert.True(copy.SnapToDefaultButton);
        Assert.True(copy.MouseSonar);
        Assert.True(copy.MouseVanish);
        Assert.False(copy.MouseClickLock);
        Assert.Equal(3, copy.MouseTrails);
    }
}
