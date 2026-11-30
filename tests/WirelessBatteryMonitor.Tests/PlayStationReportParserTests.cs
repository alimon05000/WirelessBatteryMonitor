using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.Providers.Parsers;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public class PlayStationReportParserTests
{
    [Theory]
    [InlineData(0x00, 5, BatteryStatus.Discharging)]
    [InlineData(0x08, 85, BatteryStatus.Discharging)]
    [InlineData(0x0A, 100, BatteryStatus.Discharging)]
    [InlineData(0x14, 45, BatteryStatus.Charging)]
    [InlineData(0x1A, 100, BatteryStatus.Full)]
    [InlineData(0x1B, 100, BatteryStatus.Full)]
    public void DualShock4_UsbReport0x01_ParsesBatteryAndChargingCorrectly(byte statusByte, int expectedPct, BatteryStatus expectedStatus)
    {
        var report = new byte[64];
        report[0] = 0x01;
        report[30] = statusByte;

        var parsed = PlayStationReportParser.ParseDualShock4(report);

        Assert.True(parsed.IsValid);
        Assert.Equal(expectedPct, parsed.Percent);
        Assert.Equal(expectedStatus, parsed.Status);
    }

    [Fact]
    public void DualShock4_BluetoothExtended0x11_UsesOffset32()
    {
        var report = new byte[78];
        report[0] = 0x11;
        report[1] = 0xC0;
        report[32] = 0x07; // 75% discharging

        var parsed = PlayStationReportParser.ParseDualShock4(report);

        Assert.True(parsed.IsValid);
        Assert.Equal(75, parsed.Percent);
        Assert.Equal(BatteryStatus.Discharging, parsed.Status);
    }

    [Fact]
    public void DualShock4_ShortBasicBluetooth0x01_IsRejectedInsteadOfFabricating()
    {
        var shortReport = new byte[10];
        shortReport[0] = 0x01;

        var parsed = PlayStationReportParser.ParseDualShock4(shortReport);

        Assert.False(parsed.IsValid);
        Assert.Null(parsed.Percent);
    }

    [Theory]
    [InlineData(0x01, 53, 0x06, 65, BatteryStatus.Discharging)]
    [InlineData(0x01, 53, 0x15, 55, BatteryStatus.Charging)]
    [InlineData(0x01, 53, 0x20, 100, BatteryStatus.Full)]
    [InlineData(0x31, 54, 0x08, 85, BatteryStatus.Discharging)]
    [InlineData(0x31, 54, 0x12, 25, BatteryStatus.Charging)]
    public void DualSense_UsbAndBluetoothReports_ParseCorrectly(
        byte reportId, int offset, byte status0, int expectedPct, BatteryStatus expectedStatus)
    {
        var report = new byte[78];
        report[0] = reportId;
        report[offset] = status0;

        var parsed = PlayStationReportParser.ParseDualSense(report);

        Assert.True(parsed.IsValid);
        Assert.Equal(expectedPct, parsed.Percent);
        Assert.Equal(expectedStatus, parsed.Status);
    }
}
