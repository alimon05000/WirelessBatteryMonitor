using System.IO;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.Winter;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public sealed class WinterDesktopTests
{
    [Fact]
    public void WinterSnowEngine_ClipsOccludedWindowEdgesByZOrder()
    {
        var engine = new WinterSnowEngine(1920, 1080, 1032, seed: 42);
        var windows = new List<DesktopWindowRect>
        {
            // Topmost window covers X=300..700, Y=100..500
            new(HandleKey: 1, Left: 300, Top: 100, Right: 700, Bottom: 500),
            // Background window spans X=100..900, Y=220..700 (middle 300..700 is occluded!)
            new(HandleKey: 2, Left: 100, Top: 220, Right: 900, Bottom: 700)
        };

        engine.SyncDesktopWindows(windows);
        Assert.Equal(2, engine.WindowSurfaces.Count);

        var bg = engine.WindowSurfaces[1];
        int visibleBin = bg.WorldXToBin(150);
        int occludedBin = bg.WorldXToBin(500);

        Assert.False(bg.Occluded[visibleBin]);
        Assert.True(bg.Occluded[occludedBin]);

        // Depositing on occluded area must remain zero; visible area accumulates
        bg.DepositAt(500, 10f);
        bg.DepositAt(150, 10f);
        Assert.Equal(0f, bg.Heights[occludedBin]);
        Assert.True(bg.Heights[visibleBin] > 5f);
    }

    [Fact]
    public void WinterSnowEngine_CursorSweepCarvesDriftAndSpawnsParticles()
    {
        var engine = new WinterSnowEngine(1280, 720, 680, seed: 7);
        var settings = new WinterDesktopSettings
        {
            Enabled = true,
            AccumulateOnWindows = true,
            CursorSweepEnabled = true,
            EnableSnowplow = false
        };

        for (int x = 100; x <= 400; x += 6)
            engine.TaskbarSurface.DepositAt(x, 18f);

        int targetBin = engine.TaskbarSurface.WorldXToBin(250);
        float before = engine.TaskbarSurface.Heights[targetBin];
        Assert.True(before > 12f);

        // First frame establishes previous cursor position, second sweeps right across the drift
        engine.Step(0.033, settings, cursorX: 220, cursorY: 676, cursorValid: true);
        engine.Step(0.033, settings, cursorX: 255, cursorY: 674, cursorValid: true);

        float after = engine.TaskbarSurface.Heights[targetBin];
        Assert.True(after < before, $"Expected cursor sweep to reduce snowdrift height ({before} -> {after})");

        bool anyActiveBurst = false;
        foreach (var p in engine.BurstParticles)
        {
            if (p.Active && !p.IsSmoke) { anyActiveBurst = true; break; }
        }
        Assert.True(anyActiveBurst);
    }

    [Fact]
    public void WinterSnowEngine_SnowplowTriggersAndClearsDeepTaskbarDrift()
    {
        var engine = new WinterSnowEngine(800, 600, 560, seed: 99);
        var settings = new WinterDesktopSettings
        {
            Enabled = true,
            AccumulateOnWindows = true,
            EnableSnowplow = true,
            PlowVehicle = SnowplowVehicle.Tractor
        };

        // Pile deep snow across the taskbar (> 15.5 px avg)
        for (int x = 0; x < 800; x += 6)
            engine.TaskbarSurface.DepositAt(x, 24f);

        Assert.True(engine.TaskbarSurface.GetAverageHeight() >= 18.0);

        // Step once -> snowplow should activate automatically
        engine.Step(0.033, settings, 0, 0, cursorValid: false);
        Assert.True(engine.Plow.IsActive);

        // Simulate plow crossing the full screen (~8 seconds)
        for (int f = 0; f < 280; f++)
            engine.Step(0.033, settings, 0, 0, cursorValid: false);

        Assert.False(engine.Plow.IsActive);
        Assert.True(engine.TaskbarSurface.GetAverageHeight() < 8.0);
    }

    [Fact]
    public void CustomSpriteProcessor_RemovesUniformBorderBackgroundWhilePreservingSubject()
    {
        const int w = 40;
        const int h = 40;
        var bgra = new byte[w * h * 4];

        // Fill uniform white background (255, 255, 255, 255)
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = 255;
            bgra[i + 1] = 255;
            bgra[i + 2] = 255;
            bgra[i + 3] = 255;
        }

        // Paint a vibrant orange cat/logo square in center (12..28, 12..28)
        for (int y = 12; y <= 28; y++)
        {
            for (int x = 12; x <= 28; x++)
            {
                int off = (y * w + x) * 4;
                bgra[off] = 20;      // B
                bgra[off + 1] = 110; // G
                bgra[off + 2] = 240; // R
                bgra[off + 3] = 255; // A
            }
        }

        CustomSpriteProcessor.RemoveBorderBackgroundInPlace(bgra, w, h, colorTolerance: 50.0);

        // Corner background must now be completely transparent
        Assert.Equal(0, bgra[3]);
        Assert.Equal(0, bgra[((h - 1) * w + (w - 1)) * 4 + 3]);

        // Center of subject must remain completely opaque
        Assert.Equal(255, bgra[(20 * w + 20) * 4 + 3]);
    }

    [Fact]
    public void SettingsService_PersistsWinterDesktopPreferencesAcrossReload()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"wbm_winter_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");

        try
        {
            var s1 = new SettingsService(path);
            Assert.True(s1.Current.Winter.Enabled); // Enabled by default starting v1.8.1!
            Assert.True(s1.Current.Winter.DefaultEnabledMigrationV181Applied);

            s1.Update(s =>
            {
                s.Winter.Enabled = false;
                s.Winter.Intensity = SnowIntensity.Blizzard;
                s.Winter.GarlandStyle = GarlandMode.Wave;
                s.Winter.PlowVehicle = SnowplowVehicle.Penguin;
                s.Winter.WallpaperScene = WinterWallpaperScene.CabinInForest;
                s.Winter.WallpaperLayerMode = WinterWallpaperLayerMode.BehindAllWindows;
                s.Winter.RedWinterCursor = true;
            });

            var s2 = new SettingsService(path);
            Assert.False(s2.Current.Winter.Enabled); // Manual toggle OFF must stay respected!
            Assert.Equal(SnowIntensity.Blizzard, s2.Current.Winter.Intensity);
            Assert.Equal(GarlandMode.Wave, s2.Current.Winter.GarlandStyle);
            Assert.Equal(SnowplowVehicle.Penguin, s2.Current.Winter.PlowVehicle);
            Assert.Equal(WinterWallpaperScene.CabinInForest, s2.Current.Winter.WallpaperScene);
            Assert.Equal(WinterWallpaperLayerMode.BehindAllWindows, s2.Current.Winter.WallpaperLayerMode);
            Assert.True(s2.Current.Winter.RedWinterCursor);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void WinterSnowEngine_RollingSnowballsAndStackingThreeBallsBuildsSnowman()
    {
        var engine = new WinterSnowEngine(1280, 720, 680, seed: 12);
        for (int x = 100; x <= 700; x += 6)
            engine.TaskbarSurface.DepositAt(x, 20f);

        // 1. Roll first big snowball along taskbar snowdrift and drop at X=320
        var b1 = engine.BeginSnowballDrag(220, 672);
        double initialR = b1.Radius;
        for (int step = 0; step < 10; step++)
            engine.UpdateSnowballDrag(220 + (step + 1) * 10, 672, 10, 0);
        Assert.True(b1.Radius > initialR + 3.0, $"Snowball should grow while rolling on snow ({initialR} -> {b1.Radius})");
        bool built1 = engine.ReleaseSnowballDrag(320, 672);
        Assert.False(built1);
        Assert.Single(engine.Snowballs);
        Assert.Equal(1, engine.Snowballs[0].StackCount);

        // 2. Roll second snowball and place it right on top of the first -> becomes a 2-ball stack!
        var b2 = engine.BeginSnowballDrag(480, 672);
        for (int step = 0; step < 6; step++)
            engine.UpdateSnowballDrag(480 - (step + 1) * 10, 672, -10, 0);
        engine.UpdateSnowballDrag(320, b1.TopY - 8, 0, -4);
        Assert.NotNull(engine.SnapTargetSnowball);
        bool built2 = engine.ReleaseSnowballDrag(320, b1.TopY - 8);
        Assert.False(built2);
        Assert.Single(engine.Snowballs);
        Assert.Equal(2, engine.Snowballs[0].StackCount);

        // 3. Roll third snowball (head) and stack onto the 2-ball stack -> POOF! Complete Snowman!
        var b3 = engine.BeginSnowballDrag(520, 672);
        engine.UpdateSnowballDrag(320, engine.Snowballs[0].TopY - 6, 0, -4);
        Assert.NotNull(engine.SnapTargetSnowball);
        bool builtSnowman = engine.ReleaseSnowballDrag(320, engine.Snowballs[0].TopY - 6);

        Assert.True(builtSnowman);
        Assert.Empty(engine.Snowballs);
        Assert.Single(engine.Snowmen);
    }

    [Fact]
    public void WinterSnowEngine_ShovelClearsWiderSwathAndClearWaveWipesAllSnow()
    {
        var engineMitten = new WinterSnowEngine(1000, 600, 560, seed: 5);
        var engineShovel = new WinterSnowEngine(1000, 600, 560, seed: 5);
        for (int x = 100; x <= 600; x += 6)
        {
            engineMitten.TaskbarSurface.DepositAt(x, 20f);
            engineShovel.TaskbarSurface.DepositAt(x, 20f);
        }

        var mittenCfg = new WinterDesktopSettings { Enabled = true, CursorSweepEnabled = true, CursorTool = WinterCursorTool.Mitten, EnableSnowplow = false };
        var shovelCfg = new WinterDesktopSettings { Enabled = true, CursorSweepEnabled = true, CursorTool = WinterCursorTool.Shovel, EnableSnowplow = false };

        engineMitten.Step(0.033, mittenCfg, 300, 555, true);
        engineMitten.Step(0.033, mittenCfg, 340, 555, true);

        engineShovel.Step(0.033, shovelCfg, 300, 555, true);
        engineShovel.Step(0.033, shovelCfg, 340, 555, true);

        // Shovel must clear significantly more snow than Mitten in a single sweep!
        Assert.True(engineShovel.TaskbarSurface.GetAverageHeight() < engineMitten.TaskbarSurface.GetAverageHeight());

        // Trigger "Убрать всё сразу" wave and advance ~0.8s -> all snowdrifts, snowballs, and snowmen are gone!
        engineShovel.SpawnSnowmanOnBestSurface();
        engineShovel.ClearAllSnowWithWave();
        var waveCfg = new WinterDesktopSettings { Enabled = true, AccumulateOnWindows = false, EnableSnowplow = false };
        for (int i = 0; i < 30; i++)
            engineShovel.Step(0.033, waveCfg, 0, 0, false);

        Assert.Equal(0.0, engineShovel.TaskbarSurface.GetAverageHeight());
        Assert.Empty(engineShovel.Snowmen);
        Assert.Empty(engineShovel.Snowballs);
        Assert.True(engineShovel.ClearWaveProgress < 0);
    }

    [Fact]
    public void WinterSnowEngine_HidingSnowCoveredWindowCascadesSnowDownOntoTaskbar()
    {
        var engine = new WinterSnowEngine(1000, 600, 560, seed: 33);
        var cfg = new WinterDesktopSettings
        {
            Enabled = true,
            AccumulateOnWindows = true,
            EnableSnowplow = false
        };

        // Track one open window at Y=180 and pile thick snow on top of it
        engine.SyncDesktopWindows([new DesktopWindowRect(42, Left: 200, Top: 180, Right: 520, Bottom: 420)]);
        var winSurf = engine.WindowSurfaces[0];
        for (double x = 210; x <= 510; x += 6)
            winSurf.DepositAt(x, 12f);

        Assert.Equal(0.0, engine.TaskbarSurface.GetAverageHeight());

        // User minimizes/hides the window -> snow immediately spawns falling clumps!
        engine.SyncDesktopWindows(Array.Empty<DesktopWindowRect>());
        Assert.Empty(engine.WindowSurfaces);

        int activeClumps = 0;
        foreach (var c in engine.FallingClumps)
            if (c.Active) activeClumps++;
        Assert.True(activeClumps > 20, $"Expected falling avalanche clumps, got {activeClumps}");

        // Advance simulation ~1.5s so the falling avalanche reaches the taskbar snowbank
        for (int f = 0; f < 55; f++)
            engine.Step(0.033, cfg, 0, 0, cursorValid: false);

        // Taskbar snow directly beneath the hidden window (X=210..510) must now have accumulated!
        int underBin = engine.TaskbarSurface.WorldXToBin(360);
        Assert.True(engine.TaskbarSurface.Heights[underBin] > 4.0f,
            $"Expected falling snow from hidden window to pile up on taskbar, got height={engine.TaskbarSurface.Heights[underBin]}");
    }

    [Fact]
    public void WinterCursorService_GeneratesCrispRedWinterArrowAndHandBitmaps()
    {
        using var arrow = WinterCursorService.RenderRedWinterArrowBitmap(48);
        using var hand = WinterCursorService.RenderRedWinterHandBitmap(48);

        Assert.Equal(48, arrow.Width);
        Assert.Equal(48, arrow.Height);
        Assert.Equal(48, hand.Width);
        Assert.Equal(48, hand.Height);

        // Far corner must be transparent
        Assert.Equal(0, arrow.GetPixel(47, 47).A);
        Assert.Equal(0, hand.GetPixel(47, 0).A);

        // Interior pixels must contain vibrant crimson red (R >> G && R >> B)
        int redPixels = 0;
        for (int y = 0; y < 48; y++)
        {
            for (int x = 0; x < 48; x++)
            {
                var px = arrow.GetPixel(x, y);
                if (px.A > 200 && px.R > 160 && px.R > px.G + 80 && px.R > px.B + 80)
                    redPixels++;
            }
        }
        Assert.True(redPixels > 80, $"Expected rich red pointer interior pixels, found {redPixels}");
    }

    [Fact]
    public void SettingsService_UpgradeFromLegacyConfig_EnablesSnowOnceThenRespectsManualOff()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"wbm_winter_mig_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");

        try
        {
            // Simulate a v1.8.0 settings.json where Winter.Enabled was false and migration flag didn't exist yet
            File.WriteAllText(path, """{ "winter": { "enabled": false, "intensity": "Medium" } }""");

            // First launch after v1.8.1 update: migration enables snow automatically once!
            var upgraded = new SettingsService(path);
            Assert.True(upgraded.Current.Winter.Enabled);
            Assert.True(upgraded.Current.Winter.DefaultEnabledMigrationV181Applied);

            // User explicitly turns snow OFF -> must remain OFF on next restart
            upgraded.Update(s => s.Winter.Enabled = false);

            var nextLaunch = new SettingsService(path);
            Assert.False(nextLaunch.Current.Winter.Enabled);
            Assert.True(nextLaunch.Current.Winter.DefaultEnabledMigrationV181Applied);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void WinterSnowEngine_OccludesFallingSnowBehindOpenAndMaximizedWindows()
    {
        var engine = new WinterSnowEngine(1920, 1080, 1032, seed: 11);
        long v0 = engine.OcclusionVersion;

        engine.SyncDesktopWindows(new[]
        {
            // Normal window at (300..900, 150..650) -> both occludes falling snow AND collects top snowdrift!
            new DesktopWindowRect(HandleKey: 10, Left: 300, Top: 150, Right: 900, Bottom: 650),
            // Maximized window at (0..1920, 0..1032) -> no top snowdrift room, MUST still occlude falling snow!
            new DesktopWindowRect(HandleKey: 20, Left: 0, Top: 0, Right: 1920, Bottom: 1032)
        });

        Assert.True(engine.OcclusionVersion > v0);
        Assert.Equal(2, engine.OccludingWindows.Count);
        Assert.Single(engine.WindowSurfaces); // Only HandleKey 10 has Top >= 12

        // Flake strictly inside the open window is occluded (goes behind window)
        Assert.True(engine.IsFlakeFullyOccluded(600, 400, 3.0));
        // Flake in taskbar area below maximized window (Y=1050) is NOT occluded
        Assert.False(engine.IsFlakeFullyOccluded(600, 1050, 3.0));

        // Now test single non-maximized window: area above Top (Y=120) and beside window (X=100) stays visible!
        engine.SyncDesktopWindows([new DesktopWindowRect(HandleKey: 10, Left: 300, Top: 150, Right: 900, Bottom: 650)]);
        Assert.Single(engine.OccludingWindows);
        Assert.True(engine.IsFlakeFullyOccluded(600, 350, 3.0));
        Assert.False(engine.IsFlakeFullyOccluded(600, 140, 3.0)); // Falling toward top drift -> visible!
        Assert.False(engine.IsFlakeFullyOccluded(120, 350, 3.0)); // Open desktop to the left -> visible!
    }
}
