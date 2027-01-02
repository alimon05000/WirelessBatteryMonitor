using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.Providers;
using WirelessBatteryMonitor.Services.Providers.Parsers;
using Xunit;
using HidDesc = WirelessBatteryMonitor.Services.Providers.Parsers.RadioDongleParsers.HidInterfaceDescriptor;

namespace WirelessBatteryMonitor.Tests;

public class AjazzKeyboardTests
{
    [Theory]
    [InlineData(0xFDFD, 0xFF68, 0x61, 65, 65, 2, true)]
    [InlineData(0xFDFD, 0xFF68, 0x61, 65, 65, 4, true)]
    [InlineData(0xFDFD, 0xFF68, 0x61, 65, 4097, 2, false)]
    [InlineData(0xFDFD, 0xFF68, 0x62, 65, 65, 4, false)]
    [InlineData(0xFEFE, 0xFF68, 0x61, 65, 65, 4, false)]
    public void Ak820Pro_RecognizesOnlyShortVendorReportsOnAlternateReceiverInterface(
        ushort pid, ushort page, ushort usage, ushort input, ushort output, int iface, bool expected)
    {
        RadioDongleParsers.HidInterfaceDescriptor[] descriptors = [new(page, usage, input, output, 0, iface)];
        Assert.Equal(expected, RadioDongleParsers.IsRadio24GhzPeripheral(0x0C45, pid, "AK820 Pro", null, descriptors));
    }

    [Fact]
    public void ParseUsbInterfaceNumber_ExtractsCompositeInterfaceFromPathAndInstanceId()
    {
        Assert.Equal(3, RadioDongleParsers.ParseUsbInterfaceNumber(@"\\?\hid#vid_05ac&pid_024f&mi_03&col01#7&123456&0&0000#{4d1e55b2}"));
        Assert.Equal(1, RadioDongleParsers.ParseUsbInterfaceNumber(@"HID\VID_320F&PID_50C3&MI_01&COL02\7&ABCDEF&0&0001"));
        Assert.Equal(0, RadioDongleParsers.ParseUsbInterfaceNumber(@"HID\VID_1A2C&PID_8FFF&MI_00\6&987654&0&0000"));
        Assert.Equal(10, RadioDongleParsers.ParseUsbInterfaceNumber(@"HID\VID_0C45&PID_FEFE&MI_0A\7&111"));
        Assert.Null(RadioDongleParsers.ParseUsbInterfaceNumber(@"HID\VID_05AC&PID_024F\7&123456"));
        Assert.Null(RadioDongleParsers.ParseUsbInterfaceNumber(null));
    }

    [Fact]
    public void SharedAppleVid05Ac024F_AcceptsAjazzSonixAndByDongles_RejectsWiredAppleAndQmkKeyboards()
    {
        // 1. AJAZZ AK820 MAX 2.4G dongle (MI_03, FF60:0061, 33/33) -> ACCEPTED
        var ajazzAk820Max = new HidDesc[]
        {
            new(0x0001, 0x0006, 9, 2, 0, InterfaceNumber: 0),
            new(0xFF60, 0x0061, 33, 33, 0, InterfaceNumber: 3),
        };
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x05AC, 0x024F, "AJAZZ AK820 MAX 2.4G", null, ajazzAk820Max));
        Assert.True(RadioDongleParsers.HasSonix05AcWirelessLayout(ajazzAk820Max));
        Assert.False(RadioDongleParsers.HasBy05AcWirelessLayout(ajazzAk820Max));

        // 2. Wired QMK keyboard reusing 05AC:024F (FF60:0061 on MI_01, NOT MI_03) -> REJECTED!
        var wiredQmk = new HidDesc[]
        {
            new(0x0001, 0x0006, 9, 2, 0, InterfaceNumber: 0),
            new(0xFF60, 0x0061, 33, 33, 0, InterfaceNumber: 1),
        };
        Assert.False(RadioDongleParsers.IsRadio24GhzPeripheral(0x05AC, 0x024F, "Custom QMK Keyboard", null, wiredQmk));

        // 3. Real wired Apple keyboard (no FF60:0061 MI_03, no BY MI_01) -> REJECTED!
        var wiredApple = new HidDesc[]
        {
            new(0x0001, 0x0006, 9, 2, 0, InterfaceNumber: 0),
            new(0x000C, 0x0001, 2, 0, 0, InterfaceNumber: 1),
        };
        Assert.False(RadioDongleParsers.IsRadio24GhzPeripheral(0x05AC, 0x024F, "Apple Keyboard", "Apple Inc.", wiredApple));

        // 4. BY/MCHOSE 05AC:024F wireless dongle (MI_01 FF02:0002 20/20 + FF04:0002 feature) -> ACCEPTED
        var byDongle = new HidDesc[]
        {
            new(0xFF02, 0x0002, 20, 20, 0, InterfaceNumber: 1),
            new(0xFF04, 0x0002, 0, 0, 65, InterfaceNumber: 1),
        };
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x05AC, 0x024F, "2.4G Wireless Receiver", null, byDongle));
        Assert.True(RadioDongleParsers.HasBy05AcWirelessLayout(byDongle));
    }

    [Fact]
    public void Sonix2001Protocol_BuildsRequestAndParsesPrefixedUnprefixedAsleepAndLofree()
    {
        var req = RadioDongleParsers.BuildSonixBatteryRequest(33);
        Assert.Equal(33, req.Length);
        Assert.Equal(0x00, req[0]);
        Assert.Equal(0x20, req[1]);
        Assert.Equal(0x01, req[2]);
        Assert.Equal(0x21, req[32]);

        // 65-byte padded request for 0C45:FEF9 / FEFA keeps checksum at byte 32
        var req65 = RadioDongleParsers.BuildSonixBatteryRequest(65);
        Assert.Equal(65, req65.Length);
        Assert.Equal(0x21, req65[32]);

        // Windows Report-ID-0-prefixed reply: AJAZZ AK820 Pro at 84%
        var respPrefixed = new byte[33];
        respPrefixed[0] = 0x00;
        respPrefixed[1] = 0x20;
        respPrefixed[2] = 0x01;
        respPrefixed[3] = 0x00;
        respPrefixed[4] = 84;
        var (b1, zero1) = RadioDongleParsers.ParseSonixBatteryResponse(respPrefixed);
        Assert.False(zero1);
        Assert.True(b1.IsValid);
        Assert.Equal(84, b1.Percent);
        Assert.Equal(BatteryStatus.Discharging, b1.Status);

        // Unprefixed 32-byte reply: AJAZZ AK820 MAX at 67%
        var respRaw = new byte[32];
        respRaw[0] = 0x20; respRaw[1] = 0x01; respRaw[2] = 0x00; respRaw[3] = 67;
        var (b2, zero2) = RadioDongleParsers.ParseSonixBatteryResponse(respRaw);
        Assert.False(zero2);
        Assert.True(b2.IsValid);
        Assert.Equal(67, b2.Percent);

        // Level 0 reply (keyboard asleep OR AK820 Max Plus needing GET_DEVICE_INFO) -> IsZeroOrAsleep=true, invalid
        respPrefixed[4] = 0;
        var (b3, zero3) = RadioDongleParsers.ParseSonixBatteryResponse(respPrefixed);
        Assert.True(zero3);
        Assert.False(b3.IsValid);

        // Out-of-range > 100 rejected
        respPrefixed[4] = 0xFF;
        var (b4, zero4) = RadioDongleParsers.ParseSonixBatteryResponse(respPrefixed);
        Assert.False(zero4);
        Assert.False(b4.IsValid);
    }

    [Fact]
    public void SonixDeviceInfoProtocol_ParsesAk820MaxPlusCaptureAndFefcMode()
    {
        // Request packets (addr 0 last=false, addr 24 last=true)
        var req0 = RadioDongleParsers.BuildSonixDeviceInfoRequest(33, address: 0, lastPacket: false);
        Assert.Equal(new byte[] { 0x00, 0xAA, 0x10, 24, 0x00, 0x00, 0x00, 0x00 }, req0[..8]);

        var req24 = RadioDongleParsers.BuildSonixDeviceInfoRequest(33, address: 24, lastPacket: true);
        Assert.Equal(new byte[] { 0x00, 0xAA, 0x10, 24, 24, 0x00, 0x00, 0x01 }, req24[..8]);

        // Real hardware-captured layout: AJAZZ AK820 Max Plus on 0C45:FEFE at 99% (0x63), workMode=2 (2.4G), discharging
        var ak820MaxPlus = new byte[33];
        ak820MaxPlus[0] = 0x00; // Windows Report ID 0
        ak820MaxPlus[1] = 0x55;
        ak820MaxPlus[2] = 0x10;
        ak820MaxPlus[3] = 24;   // 0x18
        ak820MaxPlus[4] = 0x00; // addr lo
        ak820MaxPlus[5] = 0x00; // addr hi
        ak820MaxPlus[25] = 0x02; // payload[24] = info[16] = workMode (2 = 2.4G)
        ak820MaxPlus[26] = 0x63; // payload[25] = info[17] = 99%
        ak820MaxPlus[27] = 0x00; // payload[26] = info[18] = discharging

        Assert.True(RadioDongleParsers.IsSonixDeviceInfoAckPacket(ak820MaxPlus, 0));
        var parsed99 = RadioDongleParsers.ParseSonixDeviceInfoResponse(ak820MaxPlus, fefcMode: false);
        Assert.True(parsed99.IsValid);
        Assert.Equal(99, parsed99.Percent);
        Assert.Equal(BatteryStatus.Discharging, parsed99.Status);

        // Charging at 72%
        ak820MaxPlus[26] = 72;
        ak820MaxPlus[27] = 1;
        var parsedChg = RadioDongleParsers.ParseSonixDeviceInfoResponse(ak820MaxPlus, fefcMode: false);
        Assert.True(parsedChg.IsValid);
        Assert.Equal(72, parsedChg.Percent);
        Assert.Equal(BatteryStatus.Charging, parsedChg.Status);

        // 0C45:FEFC (FF80:0001) short query & reply
        var reqFefc = RadioDongleParsers.BuildSonixDeviceInfoRequest(33, fefcShort: true);
        Assert.Equal(new byte[] { 0x00, 0xAA, 0x10, 0x00 }, reqFefc[..4]);

        var respFefc = new byte[33];
        respFefc[0] = 0x00;
        respFefc[1] = 0x55;
        respFefc[2] = 0x10;
        respFefc[26] = 81; // payload[25] = 81%
        var parsedFefc = RadioDongleParsers.ParseSonixDeviceInfoResponse(respFefc, fefcMode: true);
        Assert.True(parsedFefc.IsValid);
        Assert.Equal(81, parsedFefc.Percent);

        // 65-byte single-shot GET_DEVICE_INFO (00 AA 10 30 00 00 00 01) for 0C45:FEFA / FEF9 / 8009 / FDFD MI_04
        var req65 = RadioDongleParsers.BuildSonixDeviceInfoRequest(65, address: 0, lastPacket: true, lengthByte: 0x30);
        Assert.Equal(65, req65.Length);
        Assert.Equal(new byte[] { 0x00, 0xAA, 0x10, 0x30, 0x00, 0x00, 0x00, 0x01 }, req65[..8]);

        var resp65 = new byte[65];
        resp65[0] = 0x00; resp65[1] = 0x55; resp65[2] = 0x10; resp65[3] = 0x30;
        resp65[25] = 0x02; // workMode = 2.4G
        resp65[26] = 87;   // 87%
        resp65[27] = 0x00;
        Assert.True(RadioDongleParsers.IsSonixDeviceInfoAckPacket(resp65, 0));
        var parsed65 = RadioDongleParsers.ParseSonixDeviceInfoResponse(resp65, fefcMode: false);
        Assert.True(parsed65.IsValid);
        Assert.Equal(87, parsed65.Percent);

        // Legacy AK820 Pro 0xFF13 Feature Report (0C45:8009 / 800A) with 0xFF = wired full 100%
        var featReq = RadioDongleParsers.BuildSonixLegacyFeatureBatteryRequest(65);
        Assert.Equal(new byte[] { 0x00, 0x20, 0x01 }, featReq[..3]);
        var featRespFull = new byte[65];
        featRespFull[0] = 0x00; featRespFull[1] = 0x20; featRespFull[2] = 0x01; featRespFull[4] = 0xFF;
        var parsedFeatFull = RadioDongleParsers.ParseSonixLegacyFeatureBatteryResponse(featRespFull);
        Assert.True(parsedFeatFull.IsValid);
        Assert.Equal(100, parsedFeatFull.Percent);
        Assert.Equal(BatteryStatus.Full, parsedFeatFull.Status);

        // 0C45:FEFA (MI_03 FF60:0061 65/65 + MI_04 FF59:0061 65/65) and 0C45:8009 (FF13 feature) discovery
        var fefaDesc = new HidDesc[]
        {
            new(0xFF60, 0x0061, 65, 65, 0, InterfaceNumber: 3),
            new(0xFF59, 0x0061, 65, 65, 0, InterfaceNumber: 4),
        };
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x0C45, 0xFEFA, "2.4G Dongle", null, fefaDesc));

        var ak820WiredDesc = new HidDesc[] { new(0xFF13, 0x0001, 65, 65, 65, InterfaceNumber: 3) };
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x0C45, 0x8009, "AK820", null, ak820WiredDesc));
        Assert.Equal("AJAZZ AK820 Pro", RadioDongleParsers.TryGetKnownModelName(0x0C45, 0x8009));

        // 0C45 webcam with no SONiX keyboard HID collection must still be REJECTED
        var webcamDesc = new HidDesc[] { new(0x000C, 0x0001, 2, 0, 0, InterfaceNumber: 0) };
        Assert.False(RadioDongleParsers.IsRadio24GhzPeripheral(0x0C45, 0x8009, "USB Camera", null, webcamDesc));
    }

    [Fact]
    public void SemicoProtocol_Ak820MaxPlusAndX98_ParsesOnlineOfflineAndRejectsInvalid()
    {
        var req = RadioDongleParsers.BuildSemicoBatteryRequest(65);
        Assert.Equal(65, req.Length);
        Assert.Equal(new byte[] { 0x00, 0xAA, 0x55, 0xCC, 0x33, 0x0E }, req[..6]);

        // Discovery: 1A2C:8FFF & 1A2C:A036 require FF02:0002 65/65; wired 1A2C keyboards rejected!
        var semicoDesc = new HidDesc[] { new(0xFF02, 0x0002, 65, 65, 0, InterfaceNumber: 0) };
        var wiredSemicoDesc = new HidDesc[] { new(0x0001, 0x0006, 9, 2, 0, InterfaceNumber: 0) };
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x1A2C, 0x8FFF, "2.4 Wireless Device", null, semicoDesc));
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x1A2C, 0xA036, "AJAZZ AK820 Max Plus", null, semicoDesc));
        Assert.False(RadioDongleParsers.IsRadio24GhzPeripheral(0x1A2C, 0x2124, "USB Keyboard", "SEMICO", wiredSemicoDesc));
        Assert.Equal("AJAZZ AK820 Max Plus", RadioDongleParsers.TryGetKnownModelName(0x1A2C, 0xA036));

        // Online 97% (0x61), state=1 (Report-ID-0-prefixed 65-byte Windows buffer)
        var respOnline = new byte[65];
        respOnline[0] = 0x00;
        respOnline[1] = 0xAA; respOnline[2] = 0x55; respOnline[3] = 0xCC; respOnline[4] = 0x33; respOnline[5] = 0x0E;
        respOnline[6] = 0x61; // 97%
        respOnline[7] = 0x01;
        var (b1, off1) = RadioDongleParsers.ParseSemicoBatteryResponse(respOnline);
        Assert.False(off1);
        Assert.True(b1.IsValid);
        Assert.Equal(97, b1.Percent);
        Assert.Equal(BatteryStatus.Discharging, b1.Status);

        // Unprefixed 100% (0x64), state=3
        var (b2, off2) = RadioDongleParsers.ParseSemicoBatteryResponse(new byte[] { 0xAA, 0x55, 0xCC, 0x33, 0x0E, 0x64, 0x03 });
        Assert.False(off2);
        Assert.True(b2.IsValid);
        Assert.Equal(100, b2.Percent);

        // Keyboard switched off / offline: state == 0 -> IsOffline=true, invalid
        var (b3, off3) = RadioDongleParsers.ParseSemicoBatteryResponse(new byte[] { 0xAA, 0x55, 0xCC, 0x33, 0x0E, 0x50, 0x00 });
        Assert.True(off3);
        Assert.False(b3.IsValid);

        // Invalid state (>3) or invalid level (>100 or 0) rejected
        Assert.False(RadioDongleParsers.ParseSemicoBatteryResponse(new byte[] { 0xAA, 0x55, 0xCC, 0x33, 0x0E, 0x65, 0x01 }).Battery.IsValid);
        Assert.False(RadioDongleParsers.ParseSemicoBatteryResponse(new byte[] { 0xAA, 0x55, 0xCC, 0x33, 0x0E, 0x50, 0x04 }).Battery.IsValid);
        Assert.False(RadioDongleParsers.ParseSemicoBatteryResponse(new byte[] { 0xAA, 0x55, 0xCC, 0x33, 0x0E, 0x00, 0x01 }).Battery.IsValid);
    }

    [Fact]
    public void EvisionProtocol_AjazzAk992And5088_BuildsSeqRequestAndParsesAllStates()
    {
        var evDesc = new HidDesc[] { new(0xFF1C, 0x0092, 64, 64, 0, InterfaceNumber: 1) };
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x320F, 0x50C3, "AJAZZ AK992", null, evDesc));
        Assert.Equal("AJAZZ AK992", RadioDongleParsers.TryGetKnownModelName(0x320F, 0x50C3));
        Assert.Equal(DeviceType.Keyboard, DeviceClassifier.Classify("2.4G Wireless Receiver", vendorId: 0x320F, productId: 0x50C3));

        // Wired 320F Redragon keyboard on 320F:5000 must NOT be treated as wireless
        Assert.False(RadioDongleParsers.IsRadio24GhzPeripheral(0x320F, 0x5000, "Gaming Keyboard", "EVision", evDesc));

        // Request with seq = 0x1234 -> lo=0x34, hi=0x12
        var req = RadioDongleParsers.BuildEvisionBatteryRequest(0x1234, reportLength: 64, flag: 0x00);
        Assert.Equal(64, req.Length);
        Assert.Equal(new byte[] { 0x04, 0x34, 0x12, 0x1A, 0x00 }, req[..5]);

        // Discharging 76%
        var r1 = new byte[64];
        r1[0] = 0x04; r1[1] = 0x34; r1[2] = 0x12; r1[3] = 0x1A; r1[8] = 76; r1[9] = 0;
        var (b1, a1) = RadioDongleParsers.ParseEvisionBatteryResponse(r1, 0x1234);
        Assert.False(a1);
        Assert.True(b1.IsValid);
        Assert.Equal(76, b1.Percent);
        Assert.Equal(BatteryStatus.Discharging, b1.Status);

        // Charging 85% (state=1 or state=2 -> Charging until 100%)
        r1[8] = 85; r1[9] = 2;
        var (b2, _) = RadioDongleParsers.ParseEvisionBatteryResponse(r1, 0x1234);
        Assert.True(b2.IsValid);
        Assert.Equal(85, b2.Percent);
        Assert.Equal(BatteryStatus.Charging, b2.Status);

        // Full 100% with state=1 -> Full
        r1[8] = 100; r1[9] = 1;
        var (b3, _) = RadioDongleParsers.ParseEvisionBatteryResponse(r1, 0x1234);
        Assert.True(b3.IsValid);
        Assert.Equal(100, b3.Percent);
        Assert.Equal(BatteryStatus.Full, b3.Status);

        // Sequence mismatch rejected
        Assert.False(RadioDongleParsers.ParseEvisionBatteryResponse(r1, 0x9999).Battery.IsValid);

        // Zero level (Rainy 75 / empty reply) rejected
        r1[8] = 0; r1[9] = 0;
        Assert.False(RadioDongleParsers.ParseEvisionBatteryResponse(r1, 0x1234).Battery.IsValid);

        // Explicit sleeping reply (cmd 0xFF)
        var rSleep = new byte[64];
        rSleep[0] = 0x04; rSleep[1] = 0x34; rSleep[2] = 0x12; rSleep[3] = 0xFF;
        var (bSleep, isSleep) = RadioDongleParsers.ParseEvisionBatteryResponse(rSleep, 0x1234);
        Assert.True(isSleep);
        Assert.False(bSleep.IsValid);
    }

    [Fact]
    public void RongyuanDualSlotProtocol_ParsesKeyboardMouseBothSlotsAndReport05()
    {
        var ryDesc = new HidDesc[] { new(0xFFFF, 0x0002, 0, 0, 65, InterfaceNumber: 2) };
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x3151, 0x5007, "AJAZZ 2.4G 8K", null, ryDesc));
        Assert.True(RadioDongleParsers.IsRadio24GhzPeripheral(0x3151, 0x402D, "AJAZZ 2.4G Receiver", null, ryDesc));
        // Known wired Rongyuan mouse (3151:400B) must be excluded!
        Assert.False(RadioDongleParsers.IsRadio24GhzPeripheral(0x3151, 0x400B, "Wired Mouse", null, ryDesc));

        var req = RadioDongleParsers.BuildRongyuanStatusRequest(65);
        Assert.Equal(65, req.Length);
        Assert.Equal(0x00, req[0]);
        Assert.Equal(0xF7, req[1]);

        // Both keyboard (88%, online) and mouse (62%, online) active simultaneously
        var both = new byte[65];
        both[0] = 0x00; both[1] = 0x01; both[2] = 88; both[3] = 62; both[4] = 0; both[5] = 0;
        var parsedBoth = RadioDongleParsers.ParseRongyuanStatusResponse(both);
        Assert.True(parsedBoth.IsValid);
        Assert.True(parsedBoth.KeyboardOnline);
        Assert.Equal(88, parsedBoth.KeyboardBattery.Percent);
        Assert.True(parsedBoth.MouseOnline);
        Assert.Equal(62, parsedBoth.MouseBattery.Percent);

        // Keyboard only (mouse offline: [5] = 1)
        both[4] = 0; both[5] = 1;
        var parsedKbOnly = RadioDongleParsers.ParseRongyuanStatusResponse(both);
        Assert.True(parsedKbOnly.IsValid);
        Assert.True(parsedKbOnly.KeyboardBattery.IsValid);
        Assert.False(parsedKbOnly.MouseBattery.IsValid);

        // Unfilled all-zero reply must be rejected
        Assert.False(RadioDongleParsers.ParseRongyuanStatusResponse(new byte[65]).IsValid);

        // AJ159 PRO numbered Feature Report 0x05 (mouse=91%, kb=0)
        var rep05 = new byte[65];
        rep05[0] = 0x05; rep05[1] = 0x00; rep05[2] = 0x00; rep05[3] = 91;
        var parsed05 = RadioDongleParsers.ParseRongyuanStatusResponse(rep05);
        Assert.True(parsed05.IsValid);
        Assert.True(parsed05.MouseBattery.IsValid);
        Assert.Equal(91, parsed05.MouseBattery.Percent);
    }

    [Fact]
    public void ViaIchipAkko2420AndAjazzMiceProtocols_ParseAccurately()
    {
        // VIA custom value 7 (08 00 07)
        var viaReq = RadioDongleParsers.BuildViaCustomBatteryRequest(33);
        Assert.Equal(new byte[] { 0x00, 0x08, 0x00, 0x07 }, viaReq[..4]);
        var viaResp = new byte[33];
        viaResp[0] = 0x00; viaResp[1] = 0x08; viaResp[2] = 0x00; viaResp[3] = 0x07; viaResp[4] = 73;
        var pVia = RadioDongleParsers.ParseViaCustomBatteryResponse(viaResp);
        Assert.True(pVia.IsValid);
        Assert.Equal(73, pVia.Percent);

        // I-CHIP 056D:C077
        var ichipReq = RadioDongleParsers.BuildIchipBatteryRequest(64);
        Assert.Equal(0x0A, ichipReq[0]); Assert.Equal(0x05, ichipReq[1]);
        var ichipResp = new byte[64];
        ichipResp[0] = 0x0A; ichipResp[1] = 0x05; ichipResp[14] = 90; ichipResp[15] = 41;
        var pIchip = RadioDongleParsers.ParseIchipBatteryResponse(ichipResp);
        Assert.True(pIchip.IsValid);
        Assert.Equal(90, pIchip.Percent);

        // Akko / ODM 25A7:2420 (0x83 + 0xFB)
        var akkoReq = RadioDongleParsers.BuildAkko2420StatusRequest(65);
        Assert.Equal(0x83, akkoReq[1]); Assert.Equal(0x7C, akkoReq[8]);
        var akkoResp = new byte[65];
        akkoResp[1] = 0x00; akkoResp[2] = 66; akkoResp[3] = 1; akkoResp[4] = 1; akkoResp[5] = 0; akkoResp[6] = 1;
        var pAkko = RadioDongleParsers.ParseAkko2420StatusResponse(akkoResp);
        Assert.True(pAkko.IsValid);
        Assert.Equal(66, pAkko.Percent);
        Assert.Equal(BatteryStatus.Charging, pAkko.Status);

        // AJAZZ AJ179 V2 MAX (249A:5C2F) 33-byte summed info frame
        var aj179 = new byte[33];
        aj179[0] = 0x00; aj179[1] = 0x10; aj179[2] = 0x00; aj179[3] = 0x01; aj179[4] = 0x0B;
        aj179[14] = 88; // payload[13] = 88%
        aj179[15] = 0;  // payload[14] == 0 -> charging!
        int sum = 0;
        for (int i = 5; i < 32; i++) sum += aj179[i];
        aj179[32] = (byte)(sum & 0xFF);
        var p179 = RadioDongleParsers.ParseAjazzAj179Response(aj179);
        Assert.True(p179.IsValid);
        Assert.Equal(88, p179.Percent);
        Assert.Equal(BatteryStatus.Charging, p179.Status);

        // AJAZZ AJ200 / AJ200P (363C:ED0A)
        var aj200 = new byte[128];
        aj200[0] = 0x0B; aj200[1] = 0x13; aj200[2] = 20; aj200[3] = 0x00;
        aj200[17] = 0; aj200[18] = 79; aj200[20] = 1;
        var p200 = RadioDongleParsers.ParseAjazzAj200pResponse(aj200);
        Assert.True(p200.IsValid);
        Assert.Equal(79, p200.Percent);
        Assert.Equal(BatteryStatus.Discharging, p200.Status);

        // CompX/BY masked reply command (0xCA = 0x80 | 0x4A) and echo rejection
        var byMasked = new byte[20];
        byMasked[0] = 0x13; byMasked[1] = 0xCA; byMasked[5] = 71; byMasked[6] = 0x01;
        var pBy = RadioDongleParsers.ParseCompxKeyboardBatteryResponse(byMasked);
        Assert.True(pBy.IsValid);
        Assert.Equal(71, pBy.Percent);

        var byEcho = new byte[20];
        byEcho[0] = 0x13; byEcho[1] = 0x4A; byEcho[19] = 0x5D;
        Assert.False(RadioDongleParsers.ParseCompxKeyboardBatteryResponse(byEcho).IsValid);
    }

    [Theory]
    [InlineData("AJAZZ AK820 Pro", DeviceType.Keyboard)]
    [InlineData("AJAZZ AK820 MAX 2.4G", DeviceType.Keyboard)]
    [InlineData("AJAZZ AK820 Max Plus", DeviceType.Keyboard)]
    [InlineData("AJAZZ AK992", DeviceType.Keyboard)]
    [InlineData("AJAZZ AK980 V2", DeviceType.Keyboard)]
    [InlineData("AJAZZ AK870", DeviceType.Keyboard)]
    [InlineData("AJAZZ AK680 MAX", DeviceType.Keyboard)]
    [InlineData("AJAZZ AK966", DeviceType.Keyboard)]
    [InlineData("AJAZZ AK832 Pro", DeviceType.Keyboard)]
    [InlineData("AJAZZ AK35I V3", DeviceType.Keyboard)]
    [InlineData("AJAZZ K870T", DeviceType.Keyboard)]
    [InlineData("AJAZZ AC081", DeviceType.Keyboard)]
    [InlineData("AJAZZ AJ159 PRO", DeviceType.Mouse)]
    [InlineData("AJAZZ AJ179 APEX", DeviceType.Mouse)]
    [InlineData("AJAZZ AJ199 PRO", DeviceType.Mouse)]
    [InlineData("AJAZZ AJ200P", DeviceType.Mouse)]
    public void DeviceClassifier_ClassifiesAllAjazzKeyboardsAndMiceAccurately(string deviceName, DeviceType expected)
    {
        Assert.Equal(expected, DeviceClassifier.Classify(deviceName));
    }

    [Fact]
    public void DeviceMerger_KeepsBothSlotsOfDualSlotRongyuanReceiverSeparate()
    {
        var sharedContainer = Guid.NewGuid();
        var readings = new[]
        {
            new DeviceReading
            {
                ProviderName = "Rongyuan 2.4 GHz HID",
                FallbackId = "radio24:3151:5007:kb",
                ContainerId = sharedContainer,
                VendorId = 0x3151,
                ProductId = 0x5007,
                Name = "AJAZZ Wireless Keyboard",
                DeviceType = DeviceType.Keyboard,
                ConnectionType = ConnectionType.Radio24Ghz,
                BatteryPercent = 82,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 95,
                IsConnected = true,
                IsMultiSlotReceiverChild = true
            },
            new DeviceReading
            {
                ProviderName = "Rongyuan 2.4 GHz HID",
                FallbackId = "radio24:3151:5007:ms",
                ContainerId = sharedContainer,
                VendorId = 0x3151,
                ProductId = 0x5007,
                Name = "AJAZZ AJ159 APEX",
                DeviceType = DeviceType.Mouse,
                ConnectionType = ConnectionType.Radio24Ghz,
                BatteryPercent = 64,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 95,
                IsConnected = true,
                IsMultiSlotReceiverChild = true
            }
        };

        var merged = DeviceMerger.Merge(readings);
        Assert.Equal(2, merged.Count);
        Assert.Contains(merged, d => d.DeviceType == DeviceType.Keyboard && d.BatteryPercent == 82);
        Assert.Contains(merged, d => d.DeviceType == DeviceType.Mouse && d.BatteryPercent == 64);
    }
}
