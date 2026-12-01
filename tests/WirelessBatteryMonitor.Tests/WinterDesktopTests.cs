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
            Assert.False(s1.Current.Winter.Enabled); // Opt-in: disabled by default!

            s1.Update(s =>
            {
                s.Winter.Enabled = true;
                s.Winter.Intensity = SnowIntensity.Blizzard;
                s.Winter.GarlandStyle = GarlandMode.Wave;
                s.Winter.PlowVehicle = SnowplowVehicle.Penguin;
                s.Winter.WallpaperScene = WinterWallpaperScene.CabinInForest;
            });

            var s2 = new SettingsService(path);
            Assert.True(s2.Current.Winter.Enabled);
            Assert.Equal(SnowIntensity.Blizzard, s2.Current.Winter.Intensity);
            Assert.Equal(GarlandMode.Wave, s2.Current.Winter.GarlandStyle);
            Assert.Equal(SnowplowVehicle.Penguin, s2.Current.Winter.PlowVehicle);
            Assert.Equal(WinterWallpaperScene.CabinInForest, s2.Current.Winter.WallpaperScene);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
