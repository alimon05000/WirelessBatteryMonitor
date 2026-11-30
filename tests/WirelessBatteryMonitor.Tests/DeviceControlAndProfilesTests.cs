using System.IO;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.DeviceControl;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public class DeviceControlAndProfilesTests
{
    [Fact]
    public void LogitechDpiListParser_RealG304Payload_Parses200To12000Step50()
    {
        // Real bytes captured from live Logitech G304 Lightspeed: 00-C8 (200), E0-32 (step 50), 2E-E0 (12000)
        byte[] g304DpiWords = [0x00, 0xC8, 0xE0, 0x32, 0x2E, 0xE0, 0x00, 0x00];

        var info = LogitechControlParser.ParseDpiList(g304DpiWords);

        Assert.Equal(200, info.MinDpi);
        Assert.Equal(12000, info.MaxDpi);
        Assert.Equal(50, info.Step);
        Assert.Empty(info.DiscreteValues);
    }

    [Fact]
    public void LogitechDpiListParser_DiscreteValues_ParsesSortedList()
    {
        byte[] discrete = [0x01, 0x90, 0x03, 0x20, 0x06, 0x40, 0x00, 0x00]; // 400, 800, 1600
        var info = LogitechControlParser.ParseDpiList(discrete);

        Assert.Equal([400, 800, 1600], info.DiscreteValues);
        Assert.Equal(400, info.MinDpi);
        Assert.Equal(1600, info.MaxDpi);
    }

    [Fact]
    public void LogitechReportRateParser_RealG304Mask0x8B_ParsesAllFourRates()
    {
        var rates = LogitechControlParser.ParseReportRateList(0x8B);
        Assert.Equal([125, 250, 500, 1000], rates);
        Assert.Equal(1, LogitechControlParser.HzToIntervalMs(1000));
        Assert.Equal(2, LogitechControlParser.HzToIntervalMs(500));
        Assert.Equal(4, LogitechControlParser.HzToIntervalMs(250));
        Assert.Equal(8, LogitechControlParser.HzToIntervalMs(125));
    }

    [Fact]
    public void PlayStationOutputBuilder_BuildsValidUsbAndBluetoothReportsWithCrc32()
    {
        var ds4Usb = PlayStationOutputBuilder.BuildDualShock4UsbReport(0x10, 0x80, 0xFF, 50, 120);
        Assert.Equal(32, ds4Usb.Length);
        Assert.Equal(0x05, ds4Usb[0]);
        Assert.Equal(50, ds4Usb[4]);
        Assert.Equal(120, ds4Usb[5]);
        Assert.Equal(0x10, ds4Usb[6]);
        Assert.Equal(0x80, ds4Usb[7]);
        Assert.Equal(0xFF, ds4Usb[8]);

        var ds4Bt = PlayStationOutputBuilder.BuildDualShock4BluetoothReport(0xFF, 0x22, 0x00);
        Assert.Equal(78, ds4Bt.Length);
        Assert.Equal(0x11, ds4Bt[0]);
        uint expectedCrc = PlayStationOutputBuilder.ComputeBluetoothHidCrc32(ds4Bt.AsSpan(0, 74));
        uint actualCrc = BitConverter.ToUInt32(ds4Bt, 74);
        Assert.Equal(expectedCrc, actualCrc);

        var dsBt = PlayStationOutputBuilder.BuildDualSenseBluetoothReport(0x00, 0xFF, 0x88);
        Assert.Equal(78, dsBt.Length);
        Assert.Equal(0x31, dsBt[0]);
        Assert.Equal(0x00, dsBt[46]);
        Assert.Equal(0xFF, dsBt[47]);
        Assert.Equal(0x88, dsBt[48]);
        Assert.Equal(PlayStationOutputBuilder.ComputeBluetoothHidCrc32(dsBt.AsSpan(0, 74)), BitConverter.ToUInt32(dsBt, 74));
    }

    [Fact]
    public void NamedUserProfiles_SaveAndReloadMultiplePlayersIndependentDpiAndRemaps()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wbm_prof_{Guid.NewGuid():N}");
        var path = Path.Combine(tempDir, "settings.json");

        try
        {
            var svc1 = new SettingsService(path);
            svc1.Update(s =>
            {
                s.Profiles.Clear();

                var player1 = new UserProfile { Name = "Игрок 1" };
                player1.GetOrCreateDeviceConfig("logitech:mouse:slot1").Dpi = 800;
                player1.GetOrCreateDeviceConfig("logitech:mouse:slot1").PollingRateHz = 1000;
                player1.GetOrCreateDeviceConfig("usb:258a:010c").KeyRemaps.Add(new KeyRemapRule
                {
                    SourceVirtualKey = 0x14,
                    ActionKind = RemapActionKind.Key,
                    TargetVirtualKey = 0x1B,
                    IsEnabled = true
                });

                var brother = new UserProfile { Name = "Брат" };
                brother.GetOrCreateDeviceConfig("logitech:mouse:slot1").Dpi = 1600;
                brother.GetOrCreateDeviceConfig("logitech:mouse:slot1").PollingRateHz = 500;
                brother.GetOrCreateDeviceConfig("bt:7020846e48ec").RgbConfigured = true;
                brother.GetOrCreateDeviceConfig("bt:7020846e48ec").RgbColorHex = "#EF4444";

                s.Profiles.Add(player1);
                s.Profiles.Add(brother);
                s.ActiveProfileId = brother.Id;
            });

            var svc2 = new SettingsService(path);
            Assert.Equal(2, svc2.Current.Profiles.Count);
            Assert.Equal("Брат", svc2.Current.GetActiveProfile().Name);

            var reloadedPlayer1 = svc2.Current.Profiles.First(p => p.Name == "Игрок 1");
            var reloadedBrother = svc2.Current.Profiles.First(p => p.Name == "Брат");

            Assert.Equal(800, reloadedPlayer1.DeviceConfigs["logitech:mouse:slot1"].Dpi);
            Assert.Single(reloadedPlayer1.DeviceConfigs["usb:258a:010c"].KeyRemaps);

            Assert.Equal(1600, reloadedBrother.DeviceConfigs["logitech:mouse:slot1"].Dpi);
            Assert.Equal(500, reloadedBrother.DeviceConfigs["logitech:mouse:slot1"].PollingRateHz);
            Assert.Equal("#EF4444", reloadedBrother.DeviceConfigs["bt:7020846e48ec"].RgbColorHex);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
