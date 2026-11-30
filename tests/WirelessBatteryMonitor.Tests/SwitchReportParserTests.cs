using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.Providers.Parsers;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public class SwitchReportParserTests
{
    [Theory]
    [InlineData(0x30, 0x80, 100, BatteryStatus.Discharging)]
    [InlineData(0x30, 0x60, 75, BatteryStatus.Discharging)]
    [InlineData(0x30, 0x40, 50, BatteryStatus.Discharging)]
    [InlineData(0x30, 0x20, 25, BatteryStatus.Discharging)]
    [InlineData(0x30, 0x50, 50, BatteryStatus.Charging)]
    [InlineData(0x21, 0x90, 100, BatteryStatus.Full)]
    public void SwitchReport_ParsesBatteryLevelAndCharging(byte reportId, byte byte2, int expectedPct, BatteryStatus expectedStatus)
    {
        var report = new byte[49];
        report[0] = reportId;
        report[2] = byte2;

        var parsed = SwitchReportParser.ParseReport(report);

        Assert.True(parsed.IsValid);
        Assert.Equal(expectedPct, parsed.Percent);
        Assert.Equal(expectedStatus, parsed.Status);
    }

    [Fact]
    public void SwitchReport_UnknownReportId_IsRejected()
    {
        var report = new byte[] { 0x3F, 0x00, 0x80 };
        var parsed = SwitchReportParser.ParseReport(report);
        Assert.False(parsed.IsValid);
    }
}
