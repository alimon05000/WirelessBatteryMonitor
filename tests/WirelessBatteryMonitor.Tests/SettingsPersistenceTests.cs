using System.IO;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public class SettingsPersistenceTests
{
    [Fact]
    public void SettingsService_SavesAndReloadsAllPreferences()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wbm_test_{Guid.NewGuid():N}");
        var path = Path.Combine(tempDir, "settings.json");

        try
        {
            var svc1 = new SettingsService(path);
            svc1.Update(s =>
            {
                s.StartWithWindows = true;
                s.PollingIntervalSeconds = 30;
                s.Theme = AppTheme.Dark;
                s.LowBatteryThreshold = 15;
                s.TaskbarDisplayMode = TaskbarDisplayMode.IconPercent;
                s.HideDisconnectedDevices = true;
                var pref = s.GetOrCreateDevicePreference("bt:7020846e48ec", "DualShock 4", DeviceType.Gamepad);
                pref.ShowInTaskbar = false;
            });

            var svc2 = new SettingsService(path);
            Assert.True(svc2.Current.StartWithWindows);
            Assert.Equal(30, svc2.Current.PollingIntervalSeconds);
            Assert.Equal(AppTheme.Dark, svc2.Current.Theme);
            Assert.Equal(15, svc2.Current.LowBatteryThreshold);
            Assert.Equal(TaskbarDisplayMode.IconPercent, svc2.Current.TaskbarDisplayMode);
            Assert.True(svc2.Current.HideDisconnectedDevices);
            Assert.True(svc2.Current.DevicePreferences.TryGetValue("bt:7020846e48ec", out var reloadedPref));
            Assert.False(reloadedPref!.ShowInTaskbar);
            Assert.Equal("DualShock 4", reloadedPref.LastKnownName);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsService_CorruptFile_FallsBackToSafeDefaults()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wbm_test_{Guid.NewGuid():N}");
        var path = Path.Combine(tempDir, "settings.json");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(path, "{ broken json !!!");
            var svc = new SettingsService(path);
            Assert.Equal(15, svc.Current.PollingIntervalSeconds);
            Assert.Equal(20, svc.Current.LowBatteryThreshold);
            Assert.True(svc.Current.ShowTaskbarWidget);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
