using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public class NetworkAndUpdateTests
{
    [Theory]
    [InlineData(0, NetworkSpeedUnit.BytesPerSecond, "0 КБ/с")]
    [InlineData(512 * 1024, NetworkSpeedUnit.BytesPerSecond, "512 КБ/с")]
    [InlineData(1000 / 8.0 * 500, NetworkSpeedUnit.BitsPerSecond, "500 Кбит/с")]
    public void NetworkSpeedFormatter_FormatsZeroAndKiloUnits(double bps, NetworkSpeedUnit unit, string expected)
    {
        Assert.Equal(expected, NetworkSpeedFormatter.Format(bps, unit));
    }

    [Fact]
    public void NetworkSpeedFormatter_FormatsMegabytesAndMegabits()
    {
        var mb = NetworkSpeedFormatter.Format(12.5 * 1024 * 1024, NetworkSpeedUnit.BytesPerSecond);
        Assert.Contains("МБ/с", mb);
        Assert.Contains("12", mb);

        var mbps = NetworkSpeedFormatter.Format(100_000_000 / 8.0, NetworkSpeedUnit.BitsPerSecond);
        Assert.Contains("Мбит/с", mbps);
        Assert.Contains("100", mbps);
    }

    [Theory]
    [InlineData("v1.2.0", 1, 2, 0, true)]
    [InlineData("V2.5.1-beta.1", 2, 5, 1, true)]
    [InlineData("1.3.4", 1, 3, 4, true)]
    [InlineData("invalid", 0, 0, 0, false)]
    [InlineData("", 0, 0, 0, false)]
    public void UpdateVersionParser_ParsesReleaseTagsCorrectly(string tag, int maj, int min, int bld, bool valid)
    {
        bool ok = UpdateVersionParser.TryParseTag(tag, out var parsed);
        Assert.Equal(valid, ok);
        if (valid)
        {
            Assert.Equal(new Version(maj, min, bld), parsed);
        }
    }

    [Fact]
    public void UpdateVersionParser_ComparesVersionsAccurately()
    {
        Assert.True(UpdateVersionParser.IsNewer(new Version(1, 3, 0), new Version(1, 2, 0)));
        Assert.True(UpdateVersionParser.IsNewer(new Version(2, 0, 0), new Version(1, 9, 9)));
        Assert.False(UpdateVersionParser.IsNewer(new Version(1, 2, 0), new Version(1, 2, 0)));
        Assert.False(UpdateVersionParser.IsNewer(new Version(1, 1, 9), new Version(1, 2, 0)));
    }
}
