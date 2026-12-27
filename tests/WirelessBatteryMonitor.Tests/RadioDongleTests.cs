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
    [InlineData(0x373E, 0x0010, "Lamzu Maya X 8K Dongle", "Lamzu", true)]
    [InlineData(0x37B0, 0x0001, "Lamzu Receiver", "Lamzu", true)]
    [InlineData(0x5253, 0x1021, "MCHOSE A7 Pro", "MCHOSE", true)]
    [InlineData(0x41E4, 0x2001, "MCHOSE G87", "MCHOSE", true)]
    [InlineData(0x3837, 0x4245, "MCHOSE G3 V2", "MCHOSE", true)]
    [InlineData(0x3837, 0x418C, "MCHOSE G3 V2 Wired", "MCHOSE", false)]
    [InlineData(0x3554, 0xFA09, "AULA F75 2.4G", "AULA", true)]
    [InlineData(0x2DC8, 0x6012, "8BitDo Ultimate 2.4G", "8BitDo", true)]
    [InlineData(0x0B05, 0x1A8B, "ROG Harpe Ace Aim Lab", "ASUSTeK", true)]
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
    public void CompxProtocol_BuildsValidRequestAndParsesBatteryAndSleep()
    {
        var req = RadioDongleParsers.BuildCompxBatteryRequest();
        Assert.Equal(17, req.Length);
        Assert.Equal(0x08, req[0]);
        Assert.Equal(0x04, req[1]);
        Assert.Equal(0x49, req[16]);

        // Active discharging: 77%, not charging, 3980 mV (0x0F8C)
        var respActive = new byte[17];
        respActive[0] = 0x08;
        respActive[1] = 0x04;
        respActive[6] = 77;
        respActive[7] = 0;
        respActive[8] = 0x0F;
        respActive[9] = 0x8C;

        var parsed = RadioDongleParsers.ParseCompxBatteryResponse(respActive);
        Assert.True(parsed.IsValid);
        Assert.Equal(77, parsed.Percent);
        Assert.Equal(BatteryStatus.Discharging, parsed.Status);

        // Charging: 100%, charging=1 -> Full
        respActive[6] = 100;
        respActive[7] = 1;
        var parsedFull = RadioDongleParsers.ParseCompxBatteryResponse(respActive);
        Assert.True(parsedFull.IsValid);
        Assert.Equal(100, parsedFull.Percent);
        Assert.Equal(BatteryStatus.Full, parsedFull.Status);

        // Sleeping mouse: 0%, 0 charging, 0 mV -> rejected (invalid)
        var respSleep = new byte[17];
        respSleep[0] = 0x08;
        respSleep[1] = 0x04;
        Assert.False(RadioDongleParsers.ParseCompxBatteryResponse(respSleep).IsValid);
    }

    [Fact]
    public void LamzuAuroraProtocol_BuildsRequestsAndParsesBothLayouts()
    {
        var reqPrefixed = RadioDongleParsers.BuildLamzuAuroraBatteryRequest(65, unprefixed: false);
        Assert.Equal(65, reqPrefixed.Length);
        Assert.Equal(0x02, reqPrefixed[3]);
        Assert.Equal(0x02, reqPrefixed[4]);
        Assert.Equal(0x83, reqPrefixed[6]);

        // Windows ReportID-prefixed response: [3]=0x02, [4]=0x02, [6]=0x83, [7]=charging, [8]=pct
        var respPrefixed = new byte[65];
        respPrefixed[3] = 0x02;
        respPrefixed[4] = 0x02;
        respPrefixed[6] = 0x83;
        respPrefixed[7] = 1;
        respPrefixed[8] = 63;

        var p1 = RadioDongleParsers.ParseLamzuAuroraBatteryResponse(respPrefixed);
        Assert.True(p1.IsValid);
        Assert.Equal(63, p1.Percent);
        Assert.Equal(BatteryStatus.Charging, p1.Status);

        // Unprefixed 64-byte response: [2]=0x02, [3]=0x02, [5]=0x83, [6]=charging, [7]=pct
        var respUnprefixed = new byte[64];
        respUnprefixed[2] = 0x02;
        respUnprefixed[3] = 0x02;
        respUnprefixed[5] = 0x83;
        respUnprefixed[6] = 0;
        respUnprefixed[7] = 88;

        var p2 = RadioDongleParsers.ParseLamzuAuroraBatteryResponse(respUnprefixed);
        Assert.True(p2.IsValid);
        Assert.Equal(88, p2.Percent);
        Assert.Equal(BatteryStatus.Discharging, p2.Status);

        // Zeroed reply when mouse is sleeping -> invalid
        respUnprefixed[7] = 0;
        Assert.False(RadioDongleParsers.ParseLamzuAuroraBatteryResponse(respUnprefixed).IsValid);
    }

    [Fact]
    public void CompxKeyboardProtocol_AulaAndMchose_BuildsChecksumAndParsesBattery()
    {
        var reqAula = RadioDongleParsers.BuildCompxKeyboardBatteryRequest(subParam: 0x00, includeChecksum: true);
        Assert.Equal(20, reqAula.Length);
        Assert.Equal(0x13, reqAula[0]);
        Assert.Equal(0x4A, reqAula[1]);
        Assert.Equal(0x5D, reqAula[19]); // (0x13 + 0x4A) & 0xFF

        var reqMchose = RadioDongleParsers.BuildCompxKeyboardBatteryRequest(subParam: 0x01, includeChecksum: true);
        Assert.Equal(0x5E, reqMchose[19]);

        var resp = new byte[20];
        resp[0] = 0x13;
        resp[1] = 0x4A;
        resp[2] = 0x01;
        resp[5] = 0x34; // 52%
        resp[6] = 0x01; // Discharging

        var parsed = RadioDongleParsers.ParseCompxKeyboardBatteryResponse(resp);
        Assert.True(parsed.IsValid);
        Assert.Equal(52, parsed.Percent);
        Assert.Equal(BatteryStatus.Discharging, parsed.Status);

        resp[5] = 85;
        resp[6] = 0x10; // Charging
        var parsedChg = RadioDongleParsers.ParseCompxKeyboardBatteryResponse(resp);
        Assert.True(parsedChg.IsValid);
        Assert.Equal(85, parsedChg.Percent);
        Assert.Equal(BatteryStatus.Charging, parsedChg.Status);
    }

    [Fact]
    public void MchoseRealtekProtocol_BuildsInvertedRequestAndDecryptsResponse()
    {
        var req = RadioDongleParsers.BuildMchoseRealtekBatteryRequest(65);
        Assert.Equal(65, req.Length);
        Assert.Equal(0x11, req[0]);
        Assert.Equal(0xF9, req[1]);
        Assert.Equal(0xFF, req[2]);
        Assert.Equal(0xFF, req[64]);

        var resp = new byte[65];
        Array.Fill(resp, (byte)0xFF);
        resp[0] = 0x11;
        resp[1] = 0x00;
        resp[13] = (byte)(98 ^ 0xFF); // decrypted[11] = 98% (0x62)
        resp[14] = (byte)(0 ^ 0xFF);  // discharging

        var parsed = RadioDongleParsers.ParseMchoseRealtekBatteryResponse(resp);
        Assert.True(parsed.IsValid);
        Assert.Equal(98, parsed.Percent);
        Assert.Equal(BatteryStatus.Discharging, parsed.Status);

        // Uninitialized all-0xFF payload must be rejected
        var invalid = new byte[65];
        Array.Fill(invalid, (byte)0xFF);
        invalid[0] = 0x11;
        Assert.False(RadioDongleParsers.ParseMchoseRealtekBatteryResponse(invalid).IsValid);
    }

    [Fact]
    public void EightBitDoProtocol_ParsesConfigAndInputReports()
    {
        var cfgReq = RadioDongleParsers.Build8BitDoStatusRequest(64, shortMode: false);
        Assert.Equal(0x81, cfgReq[0]);
        Assert.Equal(0x04, cfgReq[1]);

        var cfgResp = new byte[32];
        cfgResp[0] = 0x02;
        cfgResp[1] = 0x04;
        cfgResp[18] = 74;
        var p1 = RadioDongleParsers.Parse8BitDoConfigResponse(cfgResp);
        Assert.True(p1.IsValid);
        Assert.Equal(74, p1.Percent);

        var inputResp = new byte[16];
        inputResp[0] = 0x01;
        inputResp[11] = 61;
        var p2 = RadioDongleParsers.Parse8BitDoInputReport(inputResp);
        Assert.True(p2.IsValid);
        Assert.Equal(61, p2.Percent);

        // SDL_hidapi_8bitdo enhanced Report ID 0x04 (34 bytes): byte[14] bit 7 = charging, bits 0..6 = %
        var sdlResp = new byte[34];
        sdlResp[0] = 0x04;
        sdlResp[14] = (byte)(0x80 | 82); // 82% Charging
        var p3 = RadioDongleParsers.Parse8BitDoInputReport(sdlResp);
        Assert.True(p3.IsValid);
        Assert.Equal(82, p3.Percent);
        Assert.Equal(BatteryStatus.Charging, p3.Status);

        sdlResp[14] = 100; // 100% Full
        var p4 = RadioDongleParsers.Parse8BitDoInputReport(sdlResp);
        Assert.True(p4.IsValid);
        Assert.Equal(100, p4.Percent);
        Assert.Equal(BatteryStatus.Full, p4.Status);
    }

    [Fact]
    public void AsusRogAndKeychronProtocols_ParseBatteryAndCharging()
    {
        var rogResp = new byte[65];
        rogResp[1] = 0x12;
        rogResp[2] = 0x07;
        rogResp[5] = 87;
        rogResp[10] = 1; // Charging
        var rog = RadioDongleParsers.ParseAsusRogBatteryResponse(rogResp);
        Assert.True(rog.IsValid);
        Assert.Equal(87, rog.Percent);
        Assert.Equal(BatteryStatus.Charging, rog.Status);

        var kcRaw = new byte[33];
        kcRaw[1] = 0xA4;
        kcRaw[2] = 79;
        kcRaw[5] = 0; // Discharging
        var kc1 = RadioDongleParsers.ParseKeychronRawHidBatteryResponse(kcRaw);
        Assert.True(kc1.IsValid);
        Assert.Equal(79, kc1.Percent);

        var kcFeat = new byte[16];
        kcFeat[0] = 0x52;
        kcFeat[1] = 95;
        kcFeat[4] = 1; // Charging
        var kc2 = RadioDongleParsers.ParseKeychronFeature52Response(kcFeat);
        Assert.True(kc2.IsValid);
        Assert.Equal(95, kc2.Percent);
        Assert.Equal(BatteryStatus.Charging, kc2.Status);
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

    [Fact]
    public void DeviceClassifier_ClassifiesLamzuMouseCorrectly_AndFiltersVirtualBtComPorts()
    {
        Assert.Equal(DeviceType.Mouse, WirelessBatteryMonitor.Services.Providers.DeviceClassifier.Classify("LAMZU Maya X 8K Dongle"));
        Assert.Equal(DeviceType.Keyboard, WirelessBatteryMonitor.Services.Providers.DeviceClassifier.Classify("AULA F75 2.4G"));
        Assert.True(WirelessBatteryMonitor.Services.Providers.DeviceClassifier.IsSystemOrAdapterName(
            "Стандартный последовательный порт по соединению Bluetooth (COM6)",
            @"BTHENUM\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&0002"));
        Assert.False(WirelessBatteryMonitor.Services.Providers.DeviceClassifier.IsSystemOrAdapterName(
            "G435 Bluetooth Gaming Headset",
            @"BTHENUM\DEV_40589947B06D"));
    }

    [Fact]
    public void MchoseHeadsetAndExtendedFamily_DiscoverClassifyAndParseAccurately()
    {
        // MCHOSE V9 Turbo+ (3837:600A) & V9 Pro (291D:385D) must be discovered as 2.4G headsets
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x3837, 0x600A, "MCHOSE V9 Turbo+", "C-Media Electronics Inc"));
        Assert.True(RadioDongleParsers.IsMchoseHeadset(0x3837, 0x600A, "MCHOSE V9 Turbo+"));
        Assert.Equal(DeviceType.Headphones, WirelessBatteryMonitor.Services.Providers.DeviceClassifier.Classify("MCHOSE V9 Turbo+"));

        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x291D, 0x385D, "MCHOSE V9 Pro", "MCHOSE"));
        Assert.True(RadioDongleParsers.IsMchoseHeadset(0x291D, 0x385D, "MCHOSE V9 Pro"));

        // Secondary RGB-only companion (3837:6008) and wired-only mice (418C / 40A6 / 4028) must be excluded
        Assert.False(RadioDongleParsers.IsRadio24GhzPeripheral(0x3837, 0x6008, "V9 Turbo", "wch.cn"));
        Assert.False(RadioDongleParsers.IsRadio24GhzPeripheral(0x3837, 0x418C, "MCHOSE G3 V2", "MCHOSE"));
        Assert.False(RadioDongleParsers.IsRadio24GhzPeripheral(0x3837, 0x4028, "MCHOSE K7 V2 Ultra+", "MCHOSE"));

        // MCHOSE V9 Turbo+ 64-byte Interrupt query & response (healthy + degraded 0x1A rejection)
        var hsReq = RadioDongleParsers.BuildMchoseHeadsetBatteryRequest(64);
        Assert.Equal(64, hsReq.Length);
        Assert.Equal(new byte[] { 0x55, 0x65, 0x01 }, hsReq[..3]);

        var hsOk = new byte[64];
        hsOk[0] = 0x55; hsOk[1] = 0x65; hsOk[2] = 0x64; hsOk[3] = 0x02; // 100%
        var parsedOk = RadioDongleParsers.ParseMchoseHeadsetBatteryResponse(hsOk);
        Assert.True(parsedOk.IsValid);
        Assert.Equal(100, parsedOk.Percent);
        Assert.Equal(BatteryStatus.Discharging, parsedOk.Status);

        var hsDegraded = new byte[64];
        hsDegraded[0] = 0x55; hsDegraded[1] = 0x65; hsDegraded[2] = 0x00; hsDegraded[3] = 0x1A;
        Assert.False(RadioDongleParsers.ParseMchoseHeadsetBatteryResponse(hsDegraded).IsValid);

        // MCHOSE Next-Gen 4D Mouse (K7 V2 Ultra+ 3837:1018)
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x3837, 0x1018, "MCHOSE K7 V2 Ultra+", "MCHOSE"));
        var m4dReq = RadioDongleParsers.BuildMchose4DMouseBatteryRequest(64);
        Assert.Equal(0x4D, m4dReq[0]);
        Assert.Equal(0x09, m4dReq[5]);
        Assert.Equal(0x08, m4dReq[8]); // XOR(0,0,0,9,0,1)

        var m4dResp = new byte[64];
        m4dResp[0] = 0x4D; m4dResp[4] = 0x00; m4dResp[5] = 0x09;
        m4dResp[18] = 1; m4dResp[19] = 1; m4dResp[20] = 77;
        var p4d = RadioDongleParsers.ParseMchose4DMouseBatteryResponse(m4dResp);
        Assert.True(p4d.IsValid);
        Assert.Equal(77, p4d.Percent);
        Assert.Equal(BatteryStatus.Charging, p4d.Status);

        m4dResp[8] = 0xFF; // Busy frame must be rejected
        Assert.False(RadioDongleParsers.ParseMchose4DMouseBatteryResponse(m4dResp).IsValid);

        // MCHOSE G7 Mouse (A8A5:2255)
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0xA8A5, 0x2255, "MCHOSE G7", "MCHOSE"));
        var g7Resp = new byte[65];
        g7Resp[1] = 0xAA; g7Resp[2] = 0x30; g7Resp[9] = 64;
        var pg7 = RadioDongleParsers.ParseMchoseG7BatteryResponse(g7Resp);
        Assert.True(pg7.IsValid);
        Assert.Equal(64, pg7.Percent);

        // MCHOSE V9 Turbo+ C-Media charging/full status codes (0x03 charging, 0x04 full)
        var hsCharging = new byte[64];
        hsCharging[0] = 0x55; hsCharging[1] = 0x65; hsCharging[2] = 60; hsCharging[3] = 0x03;
        var parsedChg = RadioDongleParsers.ParseMchoseHeadsetBatteryResponse(hsCharging);
        Assert.True(parsedChg.IsValid);
        Assert.Equal(60, parsedChg.Percent);
        Assert.Equal(BatteryStatus.Charging, parsedChg.Status);

        var hsFull = new byte[64];
        hsFull[0] = 0x55; hsFull[1] = 0x65; hsFull[2] = 100; hsFull[3] = 0x04;
        var parsedFull = RadioDongleParsers.ParseMchoseHeadsetBatteryResponse(hsFull);
        Assert.True(parsedFull.IsValid);
        Assert.Equal(100, parsedFull.Percent);
        Assert.Equal(BatteryStatus.Full, parsedFull.Status);
    }

    [Fact]
    public void MchoseBestechnicV9Pro2Protocol_BuildsRequestValidatesChecksumAndParsesAllStates()
    {
        // Discovery & classification for MCHOSE V9 Pro 2 (3837:6011, bestechnic) & R9 (3837:6013)
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x3837, 0x6011, "MCHOSE V9 Pro 2", "bestechnic"));
        Assert.True(RadioDongleParsers.IsMchoseHeadset(0x3837, 0x6011, "MCHOSE V9 Pro 2"));
        Assert.True(RadioDongleParsers.IsMchoseHeadset(0x3837, 0x6013, "MCHOSE R9"));

        // Request frame format: 55 AA 01 00 01 00 01 0B 00 ... (64 bytes)
        var req = RadioDongleParsers.BuildMchoseBestechnicBatteryRequest(64);
        Assert.Equal(64, req.Length);
        Assert.Equal(new byte[] { 0x55, 0xAA, 0x01, 0x00, 0x01, 0x00, 0x01, 0x0B }, req[..8]);

        // Helper to build a valid Bestechnic 0x55 0xAA reply or notification frame with XOR checksum
        static byte[] MakeBestechnicReply(byte flags, byte msgLo, byte subCmd, byte presence, byte packedLevel)
        {
            var r = new byte[64];
            r[0] = 0x55; // Report ID
            r[1] = 0xAA; // Start
            r[2] = 0x01; // Version
            r[3] = flags;
            r[4] = 0x03; // Length = subCmd + presence + packedLevel (wait: body has 2 bytes + checksum = len 3)
            r[5] = 0x00;
            r[6] = msgLo;
            r[7] = subCmd;
            r[8] = presence;
            r[9] = packedLevel;
            byte xor = (byte)(r[3] ^ r[4] ^ r[5] ^ r[6] ^ r[7] ^ r[8] ^ r[9]);
            r[10] = (flags & 1) != 0 ? xor : (byte)0;
            return r;
        }

        // 1. Discharging 82% (flags=1 with XOR checksum)
        var discharging = MakeBestechnicReply(flags: 0x01, msgLo: 0x01, subCmd: 0x0B, presence: 0x01, packedLevel: 82);
        var (b1, asleep1) = RadioDongleParsers.ParseMchoseBestechnicBatteryResponse(discharging);
        Assert.False(asleep1);
        Assert.True(b1.IsValid);
        Assert.Equal(82, b1.Percent);
        Assert.Equal(BatteryStatus.Discharging, b1.Status);

        // 2. Charging 65% (bit 7 set -> 0x80 | 65)
        var charging = MakeBestechnicReply(flags: 0x01, msgLo: 0x01, subCmd: 0x0B, presence: 0x01, packedLevel: (byte)(0x80 | 65));
        var (b2, asleep2) = RadioDongleParsers.ParseMchoseBestechnicBatteryResponse(charging);
        Assert.False(asleep2);
        Assert.True(b2.IsValid);
        Assert.Equal(65, b2.Percent);
        Assert.Equal(BatteryStatus.Charging, b2.Status);

        // 3. Full 100% on async notification (msgLo=0x04, subCmd=0x22, flags=0 no checksum)
        var notifyFull = MakeBestechnicReply(flags: 0x00, msgLo: 0x04, subCmd: 0x22, presence: 0x01, packedLevel: (byte)(0x80 | 100));
        var (b3, asleep3) = RadioDongleParsers.ParseMchoseBestechnicBatteryResponse(notifyFull);
        Assert.False(asleep3);
        Assert.True(b3.IsValid);
        Assert.Equal(100, b3.Percent);
        Assert.Equal(BatteryStatus.Full, b3.Status);

        // 4. Headset off / asleep (presence == 0) -> MUST return asleep=true, IsValid=false (never 0%!)
        var asleepFrame = MakeBestechnicReply(flags: 0x01, msgLo: 0x01, subCmd: 0x0B, presence: 0x00, packedLevel: 0);
        var (b4, asleep4) = RadioDongleParsers.ParseMchoseBestechnicBatteryResponse(asleepFrame);
        Assert.True(asleep4);
        Assert.False(b4.IsValid);

        // 5. Corrupted checksum must be rejected
        discharging[10] ^= 0xFF;
        var (b5, asleep5) = RadioDongleParsers.ParseMchoseBestechnicBatteryResponse(discharging);
        Assert.False(asleep5);
        Assert.False(b5.IsValid);
    }

    [Fact]
    public void AttackSharkR5UltraAndPage83Family_ParsesStandardSwappedAndAsleepReplies()
    {
        // Discovery, naming & classification for Attack Shark R5 Ultra (373E:0047) and ARDOR Edge Wireless (3206:0881/0861)
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x373E, 0x0047, "2.4G Wireless Receiver", null));
        Assert.Equal("Attack Shark R5 Ultra", RadioDongleParsers.TryGetKnownModelName(0x373E, 0x0047));
        Assert.Equal("Attack Shark R6", RadioDongleParsers.TryGetKnownModelName(0x373E, 0x0022));
        Assert.Equal("Attack Shark R8", RadioDongleParsers.TryGetKnownModelName(0x373E, 0x003B));
        Assert.Equal(DeviceType.Mouse, WirelessBatteryMonitor.Services.Providers.DeviceClassifier.Classify("2.4G Wireless Receiver", vendorId: 0x373E, productId: 0x0047));

        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x3206, 0x0881, "Edge Wireless White", null));
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x3206, 0x0861, "Edge Wireless White", null));
        Assert.True(RadioDongleParsers.IsArdorEdgeHeadset(0x3206, 0x0881, "Edge Wireless White"));
        Assert.Equal("ARDOR Edge Wireless White", RadioDongleParsers.TryGetKnownModelName(0x3206, 0x0881));
        Assert.Equal(DeviceType.Headphones, WirelessBatteryMonitor.Services.Providers.DeviceClassifier.Classify("Edge Wireless White"));
        Assert.Equal(DeviceType.Headphones, WirelessBatteryMonitor.Services.Providers.DeviceClassifier.Classify(null, vendorId: 0x3206, productId: 0x0861));

        // Cable self-target query (target=0x00)
        var reqSelf = RadioDongleParsers.BuildLamzuAuroraBatteryRequest(65, unprefixed: false, target: 0x00);
        Assert.Equal(0x00, reqSelf[3]);
        Assert.Equal(0x02, reqSelf[4]);
        Assert.Equal(0x83, reqSelf[6]);

        // 1. Attack Shark R5 Ultra prefixed 0xA1 reply where byte[3] != 0x02 (standard [charging, level])
        var r5Std = new byte[65];
        r5Std[0] = 0x00; // Report ID
        r5Std[1] = 0xA1;
        r5Std[3] = 0x00; // NOT 0x02 — previously broke legacy parser!
        r5Std[4] = 0x02;
        r5Std[6] = 0x83;
        r5Std[7] = 0x00; // Discharging
        r5Std[8] = 74;   // 74%
        var pStd = RadioDongleParsers.ParseLamzuAuroraBatteryResponse(r5Std);
        Assert.True(pStd.IsValid);
        Assert.Equal(74, pStd.Percent);
        Assert.Equal(BatteryStatus.Discharging, pStd.Status);

        // 2. Attack Shark R5 Ultra prefixed 0xA1 reply with SWAPPED [level, charging] layout
        var r5Swapped = new byte[65];
        r5Swapped[1] = 0xA1;
        r5Swapped[4] = 0x02;
        r5Swapped[6] = 0x83;
        r5Swapped[7] = 85;   // 85%
        r5Swapped[8] = 0x01; // Charging
        var pSwap = RadioDongleParsers.ParseLamzuAuroraBatteryResponse(r5Swapped);
        Assert.True(pSwap.IsValid);
        Assert.Equal(85, pSwap.Percent);
        Assert.Equal(BatteryStatus.Charging, pSwap.Status);

        // 3. Unprefixed 64-byte 0xA2 reply (Arbiter Akitsu / R5 Ultra)
        var r5Unprefixed = new byte[64];
        r5Unprefixed[0] = 0xA2;
        r5Unprefixed[3] = 0x02;
        r5Unprefixed[5] = 0x83;
        r5Unprefixed[6] = 0x01; // Charging
        r5Unprefixed[7] = 100;  // 100% -> Full
        var pUnp = RadioDongleParsers.ParseLamzuAuroraBatteryResponse(r5Unprefixed);
        Assert.True(pUnp.IsValid);
        Assert.Equal(100, pUnp.Percent);
        Assert.Equal(BatteryStatus.Full, pUnp.Status);

        // 4. page83 charging state 2 (cable full)
        var page83Full = new byte[65];
        page83Full[1] = 0xA1;
        page83Full[4] = 0x02;
        page83Full[6] = 0x83;
        page83Full[7] = 0x02; // Charging state 2
        page83Full[8] = 96;
        var p83 = RadioDongleParsers.ParseLamzuAuroraBatteryResponse(page83Full);
        Assert.True(p83.IsValid);
        Assert.Equal(96, p83.Percent);
        Assert.Equal(BatteryStatus.Charging, p83.Status);

        // 5. Explicit 0xA0 mouse asleep reply must be detected & rejected (never parsed as valid!)
        var asleep = new byte[65];
        asleep[1] = 0xA0;
        asleep[3] = 0x02;
        asleep[4] = 0x02;
        asleep[6] = 0x83;
        asleep[7] = 0x00;
        asleep[8] = 50;
        Assert.True(RadioDongleParsers.IsLamzuAuroraAsleepResponse(asleep));
        Assert.False(RadioDongleParsers.ParseLamzuAuroraBatteryResponse(asleep).IsValid);
    }
}
