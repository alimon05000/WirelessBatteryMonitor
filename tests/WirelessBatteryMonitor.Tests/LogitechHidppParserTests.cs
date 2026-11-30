using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.Providers.Parsers;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public class LogitechHidppParserTests
{
    [Fact]
    public void UnifiedBattery_ExactStateOfCharge_ParsesCorrectly()
    {
        var parsed = LogitechHidppParser.ParseUnifiedBattery([73, 0x04, 0x00]);
        Assert.True(parsed.IsValid);
        Assert.Equal(73, parsed.Percent);
        Assert.Equal(BatteryStatus.Discharging, parsed.Status);
    }

    [Fact]
    public void UnifiedBattery_ChargingAndFull_ParseStatus()
    {
        var charging = LogitechHidppParser.ParseUnifiedBattery([45, 0x04, 0x01]);
        Assert.True(charging.IsValid);
        Assert.Equal(45, charging.Percent);
        Assert.Equal(BatteryStatus.Charging, charging.Status);

        var full = LogitechHidppParser.ParseUnifiedBattery([100, 0x08, 0x03]);
        Assert.True(full.IsValid);
        Assert.Equal(100, full.Percent);
        Assert.Equal(BatteryStatus.Full, full.Status);
    }

    [Fact]
    public void BatteryVoltage_LithiumAndAlkaline_MapWithinRange()
    {
        // Li-Ion 4122mV -> 80%
        var li = LogitechHidppParser.ParseBatteryVoltage([0x10, 0x1A, 0x00]);
        Assert.True(li.IsValid);
        Assert.Equal(80, li.Percent);
        Assert.Equal(BatteryStatus.Discharging, li.Status);

        // AA Alkaline 1400mV (e.g. G305) -> 85%
        var aa = LogitechHidppParser.ParseBatteryVoltage([0x05, 0x78, 0x00]);
        Assert.True(aa.IsValid);
        Assert.Equal(85, aa.Percent);
    }

    [Fact]
    public void DeviceTypeMapping_MapsMouseKeyboardHeadset()
    {
        Assert.Equal(DeviceType.Keyboard, LogitechHidppParser.MapDeviceType(0));
        Assert.Equal(DeviceType.Mouse, LogitechHidppParser.MapDeviceType(3));
        Assert.Equal(DeviceType.Headphones, LogitechHidppParser.MapDeviceType(8));
    }
}
