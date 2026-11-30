using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.Providers.Parsers;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public class RadioDongleTests
{
    [Fact]
    public void BuildRazerFeatureRequest_ComputesValidXorChecksum()
    {
        var req = RadioDongleParsers.BuildRazerFeatureRequest(0x07, 0x80, 0x1F);

        Assert.Equal(91, req.Length);
        Assert.Equal(0x00, req[0]); // Report ID
        Assert.Equal(0x1F, req[2]); // Transaction ID
        Assert.Equal(0x07, req[7]); // Power class
        Assert.Equal(0x80, req[8]); // GetBatteryLevel

        byte expectedCrc = 0;
        for (int i = 3; i <= 88; i++)
            expectedCrc ^= req[i];
        Assert.Equal(expectedCrc, req[89]);
    }

    [Fact]
    public void ParseRazerBatteryResponse_ParsesPercentAndChargingStatus()
    {
        var batt = new byte[91];
        batt[1] = 0x02; // Success
        batt[10] = 204; // 204/255 = 80%

        var charge = new byte[91];
        charge[1] = 0x02;
        charge[10] = 0x01; // Charging

        var parsed = RadioDongleParsers.ParseRazerBatteryResponse(batt, charge);
        Assert.True(parsed.IsValid);
        Assert.Equal(80, parsed.Percent);
        Assert.Equal(BatteryStatus.Charging, parsed.Status);

        var discharging = RadioDongleParsers.ParseRazerBatteryResponse(batt);
        Assert.True(discharging.IsValid);
        Assert.Equal(80, discharging.Percent);
        Assert.Equal(BatteryStatus.Discharging, discharging.Status);
    }

    [Fact]
    public void ParseSteelSeries_Arctis7AndNova_ReturnsExpectedBattery()
    {
        var arctis7 = RadioDongleParsers.ParseSteelSeriesArctis7Response(new byte[] { 0x06, 0x18, 64 });
        Assert.True(arctis7.IsValid);
        Assert.Equal(64, arctis7.Percent);

        var novaCharging = RadioDongleParsers.ParseSteelSeriesNovaResponse(new byte[] { 0xB0, 0x01, 0x03, 0x00 });
        Assert.True(novaCharging.IsValid);
        Assert.Equal(75, novaCharging.Percent);
        Assert.Equal(BatteryStatus.Charging, novaCharging.Status);

        var novaOffline = RadioDongleParsers.ParseSteelSeriesNovaResponse(new byte[] { 0xB0, 0x00, 0x03, 0x00 });
        Assert.False(novaOffline.IsValid);
    }

    [Fact]
    public void ParseCorsair_VoidAndSlipstream_ReturnsExpectedBattery()
    {
        var voidCharging = RadioDongleParsers.ParseCorsairVoidResponse(new byte[] { 0x64, 0x00, 0x80 | 65, 0x00, 0x00 });
        Assert.True(voidCharging.IsValid);
        Assert.Equal(65, voidCharging.Percent);
        Assert.Equal(BatteryStatus.Charging, voidCharging.Status);

        // 845 permille = 85% (little-endian 0x034D -> [0x4D, 0x03])
        var slip = RadioDongleParsers.ParseCorsairSlipstreamResponse(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x4D, 0x03 });
        Assert.True(slip.IsValid);
        Assert.Equal(85, slip.Percent);
    }

    [Fact]
    public void ParseHyperX_CloudAlphaAndCloud2Wireless_ReturnsExpectedBattery()
    {
        var alpha = RadioDongleParsers.ParseHyperXCloudAlphaResponse(new byte[] { 0x21, 0xBB, 0x0B, 92 });
        Assert.True(alpha.IsValid);
        Assert.Equal(92, alpha.Percent);

        var cloud2 = RadioDongleParsers.ParseHyperXCloud2WirelessResponse(new byte[] { 0x06, 0, 0, 0, 0, 0, 0, 58 });
        Assert.True(cloud2.IsValid);
        Assert.Equal(58, cloud2.Percent);
    }

    [Theory]
    [InlineData(0x25A7, 0xFA61, "2.4G Wireless Receiver", "Compx", true)]
    [InlineData(0x3554, 0xF5D5, "VXE R1 PRO 2.4G", "Compx", true)]
    [InlineData(0x1532, 0x00C1, "Razer Viper V3 Pro", "Razer", true)]
    [InlineData(0x1038, 0x2202, "Arctis Nova 7", "SteelSeries", true)]
    [InlineData(0x1234, 0x5678, "Ardor Gaming 2.4G Wireless Mouse", "Ardor", true)]
    [InlineData(0x258A, 0x010C, "Gaming Keyboard", "SINO WEALTH", false)]
    [InlineData(0x046D, 0xC092, "G102 LIGHTSYNC Gaming Mouse", "Logitech", false)]
    [InlineData(0x1532, 0x0084, "Razer DeathAdder Essential", "Razer", false)]
    public void IsRadio24GhzPeripheral_DistinguishesRadioDonglesFromWiredDevices(
        ushort vid, ushort pid, string product, string manufacturer, bool expectedWireless)
    {
        bool actual = RadioDongleParsers.IsRadio24GhzPeripheral(vid, pid, product, manufacturer);
        Assert.Equal(expectedWireless, actual);
    }

    [Fact]
    public void DeviceMerger_ExcludesWiredUsbDevices_AndPreservesRadio24Ghz()
    {
        var readings = new[]
        {
            new DeviceReading
            {
                ProviderName = "USB HID",
                FallbackId = "wired:kb1",
                VendorId = 0x258A,
                ProductId = 0x010C,
                Name = "Gaming Keyboard",
                DeviceType = DeviceType.Keyboard,
                ConnectionType = ConnectionType.WiredUsb,
                BatteryPercent = null,
                BatteryStatus = BatteryStatus.WiredNoBattery,
                IsConnected = true
            },
            new DeviceReading
            {
                ProviderName = "2.4 ГГц радиоканал",
                FallbackId = "radio24:compx:1",
                VendorId = 0x25A7,
                ProductId = 0xFA61,
                Name = "VXE Wireless Mouse",
                DeviceType = DeviceType.Mouse,
                ConnectionType = ConnectionType.Radio24Ghz,
                BatteryPercent = 78,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 80,
                IsConnected = true
            }
        };

        var merged = DeviceMerger.Merge(readings);

        Assert.Single(merged);
        Assert.Equal("VXE Wireless Mouse", merged[0].Name);
        Assert.Equal(ConnectionType.Radio24Ghz, merged[0].ConnectionType);
        Assert.Equal(78, merged[0].BatteryPercent);
    }
}
