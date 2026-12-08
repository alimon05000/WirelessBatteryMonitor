using System.IO;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.Customization;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public sealed class WindowsCustomizationTests
{
    [Fact]
    public void ParseWindhawkIni_ResolvesStandardAndPortableStorageCorrectly()
    {
        const string standardIni = """
            [Storage]
            Portable=0
            AppDataPath=%ProgramData%\Windhawk
            RegistryKey=HKLM\SOFTWARE\Windhawk
            """;

        var std = WindhawkStorageHelper.ParseWindhawkIni(standardIni, @"D:\Windhawk");
        Assert.False(std.Portable);
        Assert.EndsWith(@"Windhawk", std.AppDataPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(@"HKLM\SOFTWARE\Windhawk", std.RegistryRoot);

        const string portableIni = """
            [Storage]
            Portable=1
            AppDataPath=Data
            """;

        var port = WindhawkStorageHelper.ParseWindhawkIni(portableIni, @"C:\Tools\Windhawk");
        Assert.True(port.Portable);
        Assert.Equal(Path.GetFullPath(@"C:\Tools\Windhawk\Data"), port.AppDataPath);
    }

    [Fact]
    public void BuildCompiledDllName_And_SettingsChangeTime_MatchOfficialWindhawkSpec()
    {
        Assert.Equal(
            "windows-11-taskbar-styler_1.11.2_654321.dll",
            WindhawkStorageHelper.BuildCompiledDllName("windows-11-taskbar-styler", "1.11.2", 654321));

        long nowMs = 1_700_000_000_500L;
        int nowSec = 1_700_000_000;
        Assert.Equal(nowSec, WindhawkStorageHelper.ComputeNextSettingsChangeTime(nowMs, null));
        Assert.Equal(nowSec, WindhawkStorageHelper.ComputeNextSettingsChangeTime(nowMs, nowSec - 10));
        // Same-second write must strictly advance so Windhawk Engine always triggers hot-reload!
        Assert.Equal(nowSec + 1, WindhawkStorageHelper.ComputeNextSettingsChangeTime(nowMs, nowSec));
        Assert.Equal(nowSec + 5, WindhawkStorageHelper.ComputeNextSettingsChangeTime(nowMs, nowSec + 4));
        // Positive int32 rollover wraps cleanly to 0
        Assert.Equal(0, WindhawkStorageHelper.ComputeNextSettingsChangeTime(nowMs, int.MaxValue));
    }

    [Fact]
    public void BuildRecommendedLiquidGlassPreset_IncludesAllFiveOfficialModsAndExactThemes()
    {
        var ops = WindhawkStorageHelper.BuildRecommendedLiquidGlassPreset();
        Assert.Equal(5, ops.Count);

        var tb = Assert.Single(ops, o => o.ModId == WindowsCustomizationCatalog.TaskbarStylerId);
        Assert.True(tb.Enable);
        Assert.Equal("LiquidGlass2", tb.StringSettings["theme"]);

        var sm = Assert.Single(ops, o => o.ModId == WindowsCustomizationCatalog.StartMenuStylerId);
        Assert.Equal("LiquidGlass2", sm.StringSettings["theme"]);
        Assert.Contains("StartMenuExperienceHost.exe", sm.Include);

        var nc = Assert.Single(ops, o => o.ModId == WindowsCustomizationCatalog.NotificationCenterStylerId);
        Assert.Equal("WindowGlass", nc.StringSettings["theme"]);
        Assert.Equal("Background=$Glass", nc.StringSettings["styleConstants[0]"]);
        Assert.Contains("ShellHost.exe", nc.Include);

        var dock = Assert.Single(ops, o => o.ModId == WindowsCustomizationCatalog.TaskbarDockAnimationId);
        Assert.Equal(130, dock.IntSettings["MaxScale"]);
        Assert.Equal(3, dock.IntSettings["ExcludeSystemButtonsMode"]);

        var fe = Assert.Single(ops, o => o.ModId == WindowsCustomizationCatalog.FileExplorerStylerId);
        Assert.Equal("LiquidGlass", fe.StringSettings["theme"]);
        Assert.Equal("acrylicblur", fe.StringSettings["backgroundTranslucentEffect"]);
    }

    [Fact]
    public void ExecutePlan_PortableMode_InstallsDllCleansSupersededWritesIniAndHotReloadStamp()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"wbm_wh_test_{Guid.NewGuid():N}");
        string appData = Path.Combine(tempRoot, "Data");
        string mods64 = Path.Combine(appData, "Engine", "Mods", "64");
        string stagedDir = Path.Combine(tempRoot, "Staged");
        Directory.CreateDirectory(mods64);
        Directory.CreateDirectory(stagedDir);

        try
        {
            // Plant a fake superseded old DLL to verify automatic cleanup
            string oldDll = Path.Combine(mods64, "windows-11-taskbar-styler_1.10.0_111111.dll");
            File.WriteAllBytes(oldDll, new byte[4096]);

            // Stage a valid PE-header fake DLL + .wh.cpp source
            byte[] fakePe = new byte[8192];
            fakePe[0] = (byte)'M';
            fakePe[1] = (byte)'Z';
            Assert.True(WindhawkStorageHelper.IsValidPeDllBytes(fakePe));

            string stagedDll = Path.Combine(stagedDir, "tb.dll");
            string stagedSrc = Path.Combine(stagedDir, "tb.wh.cpp");
            File.WriteAllBytes(stagedDll, fakePe);
            File.WriteAllText(stagedSrc, "// ==WindhawkMod==\n// @id windows-11-taskbar-styler\n");

            var plan = new WindhawkApplyPlan
            {
                IsPortable = true,
                InstallRoot = tempRoot,
                ExecutablePath = Path.Combine(tempRoot, "windhawk.exe"),
                AppDataPath = appData,
                Operations =
                [
                    new WindhawkModOperation
                    {
                        ModId = WindowsCustomizationCatalog.TaskbarStylerId,
                        Enable = true,
                        StagedDllPath = stagedDll,
                        TargetDllFileName = "windows-11-taskbar-styler_1.11.2_555555.dll",
                        StagedSourcePath = stagedSrc,
                        Version = "1.11.2",
                        Include = "explorer.exe",
                        Architecture = "x86-64",
                        UpdateSettings = true,
                        StringSettings = { ["theme"] = "LiquidGlass2" }
                    }
                ]
            };

            var res = WindhawkCustomizationService.ExecutePlan(plan);
            Assert.True(res.Success, res.Message);
            Assert.Equal(1, res.AppliedCount);

            // New DLL installed, superseded old DLL removed, source copied, portable INI written with SettingsChangeTime
            Assert.True(File.Exists(Path.Combine(mods64, "windows-11-taskbar-styler_1.11.2_555555.dll")));
            Assert.False(File.Exists(oldDll));
            Assert.True(File.Exists(Path.Combine(appData, "ModsSource", "windows-11-taskbar-styler.wh.cpp")));

            string iniPath = Path.Combine(appData, "Engine", "Mods", "windows-11-taskbar-styler.ini");
            Assert.True(File.Exists(iniPath));
            string iniText = File.ReadAllText(iniPath);
            var modSec = WindhawkStorageHelper.ReadIniSection(iniText, "Mod");
            var setSec = WindhawkStorageHelper.ReadIniSection(iniText, "Settings");

            Assert.Equal("0", modSec["Disabled"]);
            Assert.Equal("windows-11-taskbar-styler_1.11.2_555555.dll", modSec["LibraryFileName"]);
            Assert.Equal("explorer.exe", modSec["Include"]);
            Assert.True(int.TryParse(modSec["SettingsChangeTime"], out int stamp1) && stamp1 > 0);
            Assert.Equal("LiquidGlass2", setSec["theme"]);

            // Verify WindhawkCustomizationService reads it back accurately!
            var svc = new WindhawkCustomizationService();
            var info = new WindhawkInstallInfo { IsInstalled = true, IsPortable = true, AppDataPath = appData };
            var states = svc.ReadInstalledMods(info);
            var tbState = states[WindowsCustomizationCatalog.TaskbarStylerId];
            Assert.True(tbState.IsInstalled);
            Assert.True(tbState.IsEnabled);
            Assert.Equal("LiquidGlass2", tbState.StringSettings["theme"]);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
