using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.Providers.Parsers;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public sealed class XboxBatteryParserTests
{
    private const byte BatteryTypeAlkaline = 0x02;
    private const byte BatteryTypeNimh = 0x03;
    private const byte BatteryLevelLow = 0x01;
    private const byte BatteryLevelFull = 0x03;
    [Theory]
    [InlineData(0x84, 5, BatteryStatus.Discharging)]   // Online + Alkaline + Empty (0) -> MUST be 5%, NOT clamped 100%!
    [InlineData(0x85, 25, BatteryStatus.Discharging)]  // Online + Alkaline + Low (1)
    [InlineData(0x86, 65, BatteryStatus.Discharging)]  // Online + Alkaline + Medium (2)
    [InlineData(0x87, 100, BatteryStatus.Full)]        // Online + Alkaline + Full (3)
    [InlineData(0x88, 5, BatteryStatus.Discharging)]   // Online + Rechargeable + Empty (0)
    [InlineData(0x89, 25, BatteryStatus.Discharging)]  // Online + Rechargeable + Low (1)
    [InlineData(0x8A, 65, BatteryStatus.Discharging)]  // Online + Rechargeable + Medium (2)
    [InlineData(0x8B, 100, BatteryStatus.Full)]        // Online + Rechargeable + Full (3)
    [InlineData(0x99, 25, BatteryStatus.Charging)]     // Online + Rechargeable + Charging + Low
    [InlineData(0x9A, 65, BatteryStatus.Charging)]     // Online + Rechargeable + Charging + Medium
    public void ParseBluetoothHidBatteryByte_DecodesPackedBitfieldAccurately(byte rawByte, int expectedPct, BatteryStatus expectedStatus)
    {
        var parsed = XboxBatteryParser.ParseBluetoothHidBatteryByte(rawByte, logicalMax: 100);

        Assert.True(parsed.IsValid);
        Assert.Equal(expectedPct, parsed.Percent);
        Assert.Equal(expectedStatus, parsed.Status);
    }

    [Fact]
    public void ParseBluetoothHidBatteryByte_UsbModeWithoutCharging_ReturnsWiredNoBattery()
    {
        var parsed = XboxBatteryParser.ParseBluetoothHidBatteryByte(0x80, logicalMax: 255);

        Assert.True(parsed.IsValid);
        Assert.Null(parsed.Percent);
        Assert.Equal(BatteryStatus.WiredNoBattery, parsed.Status);
    }

    [Fact]
    public void ParseBluetoothHidBatteryByte_LinearBlePercentage_ParsesCleanly()
    {
        var parsed = XboxBatteryParser.ParseBluetoothHidBatteryByte(42, logicalMax: 100);

        Assert.True(parsed.IsValid);
        Assert.Equal(42, parsed.Percent);
        Assert.Equal(BatteryStatus.Discharging, parsed.Status);
    }

    [Fact]
    public void ReconcileWgiAndXInput_FrozenWgi100YieldsToRealXInputLowOrEmpty()
    {
        var xinputLow = XboxBatteryParser.ParseXInputBattery(BatteryTypeAlkaline, BatteryLevelLow);
        var (pct, status, conf, source) = XboxBatteryParser.ReconcileWgiAndXInput(
            wgiPercent: 100,
            wgiStatus: BatteryStatus.Full,
            wgiChargeRateMw: 0,
            xinput: xinputLow);

        Assert.Equal(25, pct);
        Assert.Equal(BatteryStatus.Discharging, status);
        Assert.Equal(78, conf);
        Assert.Equal("XInput 1.4", source);
    }

    [Fact]
    public void ReconcileWgiAndXInput_GranularWgiReadingStillBeatsCoarseXInputFull()
    {
        var xinputFull = XboxBatteryParser.ParseXInputBattery(BatteryTypeNimh, BatteryLevelFull);
        var (pct, status, conf, source) = XboxBatteryParser.ReconcileWgiAndXInput(
            wgiPercent: 48,
            wgiStatus: BatteryStatus.Discharging,
            wgiChargeRateMw: -120,
            xinput: xinputFull);

        Assert.Equal(48, pct);
        Assert.Equal(BatteryStatus.Discharging, status);
        Assert.Equal(88, conf);
        Assert.Equal("Windows.Gaming.Input", source);
    }

    [Fact]
    public void DeviceMerger_XboxFrozenPnp100_YieldsToRealXInputOrHidDrop_WhileFullStillShows100()
    {
        var cid = Guid.NewGuid();
        ulong mac = 0x112233445566;

        // Scenario A: Windows PnP froze at 100% (confidence 60), while XInput reports real Low 25% (confidence 78)
        var dropping = DeviceMerger.Merge(new[]
        {
            new DeviceReading
            {
                ProviderName = "Windows PnP Battery",
                FallbackId = $"bt:{mac:x12}",
                ContainerId = cid,
                BluetoothAddress = mac,
                VendorId = XboxBatteryParser.MicrosoftVendorId,
                Name = "Xbox Wireless Controller",
                DeviceType = DeviceType.Gamepad,
                ConnectionType = ConnectionType.BluetoothLE,
                BatteryPercent = 100,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 60,
                IsConnected = true
            },
            new DeviceReading
            {
                ProviderName = "XInput 1.4",
                FallbackId = "xinput:0",
                VendorId = XboxBatteryParser.MicrosoftVendorId,
                Name = "Xbox Wireless Controller",
                DeviceType = DeviceType.Gamepad,
                ConnectionType = ConnectionType.XboxWireless,
                BatteryPercent = 25,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 78,
                IsConnected = true
            }
        });

        Assert.Single(dropping);
        Assert.Equal(25, dropping[0].BatteryPercent);

        // Scenario B: All sources genuinely report 100% -> still displays 100% cleanly!
        var full = DeviceMerger.Merge(new[]
        {
            new DeviceReading
            {
                ProviderName = "Windows PnP Battery",
                FallbackId = $"bt:{mac:x12}",
                ContainerId = cid,
                BluetoothAddress = mac,
                VendorId = XboxBatteryParser.MicrosoftVendorId,
                Name = "Xbox Wireless Controller",
                DeviceType = DeviceType.Gamepad,
                ConnectionType = ConnectionType.BluetoothLE,
                BatteryPercent = 100,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 60,
                IsConnected = true
            },
            new DeviceReading
            {
                ProviderName = "XInput 1.4",
                FallbackId = "xinput:0",
                VendorId = XboxBatteryParser.MicrosoftVendorId,
                Name = "Xbox Wireless Controller",
                DeviceType = DeviceType.Gamepad,
                ConnectionType = ConnectionType.XboxWireless,
                BatteryPercent = 100,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 40,
                IsConnected = true
            }
        });

        Assert.Single(full);
        Assert.Equal(100, full[0].BatteryPercent);
    }
}
