using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Providers.Parsers;

/// <summary>
/// Pure, unit-testable HID battery protocol builders/parsers and 2.4 GHz radio dongle classifier
/// covering Razer, SteelSeries, HyperX, Corsair, and generic 2.4 GHz wireless dongles.
/// </summary>
public static class RadioDongleParsers
{
    public const ushort RazerVid = 0x1532;
    public const ushort SteelSeriesVid = 0x1038;
    public const ushort CorsairVid = 0x1B1C;
    public const ushort HyperXKingstonVid = 0x0951;
    public const ushort HyperXHpVid = 0x03F0;
    public const ushort CompxVid1 = 0x25A7;
    public const ushort CompxVid2 = 0x3554;
    public const ushort CompxVid3 = 0x373B;
    public const ushort LamzuAuroraVid1 = 0x373E;
    public const ushort LamzuAuroraVid2 = 0x37B0;
    public const ushort NordicVid = 0x1915;

    // Known dedicated 2.4 GHz wireless dongle silicon/brand Vendor IDs
    private static readonly HashSet<ushort> DedicatedRadioVendorIds =
    [
        0x25A7, // Compx 2.4G wireless mice/keyboards (VGN/VXE, Ajazz, Attack Shark, Redragon, Ardor, etc.)
        0x3554, // Compx / CX52850 2.4G wireless high-polling receivers (Lamzu, VXE, VGN, ATK, Darmoshark, etc.)
        0x373B, // Compx 2.4G wireless dongles (Lamzu, etc.)
        0x373E, // Lamzu Aurora 2.4G / 4K / 8K wireless receivers (Maya X, Paro, Inca, Thorn, Atlantis)
        0x37B0, // Lamzu Aurora 2.4G wireless receivers
        0x1915, // Nordic Semiconductor 2.4G RF dongles (Lamzu, Pulsar, Endgame Gear, etc.)
        0x248A, // Telink / Maxxter 2.4G wireless receivers
        0x24AE, // Rapoo 2.4G wireless receivers
        0x062A, // MosArt 2.4G wireless receivers
        0x1D57, // Xenta / generic 2.4G wireless receivers
    ];

    /// <summary>
    /// Determines if a USB HID peripheral is connected via a 2.4 GHz wireless radio dongle (never wired-only).
    /// </summary>
    public static bool IsRadio24GhzPeripheral(ushort vid, ushort pid, string? productName, string? manufacturer)
    {
        if (vid == 0 || pid == 0)
            return false;

        // 1. Known wireless-only chipset / dongle Vendor IDs
        if (DedicatedRadioVendorIds.Contains(vid))
            return true;

        // 2. Known Razer / SteelSeries / Corsair / HyperX wireless dongle PIDs
        if (IsKnownRazerWirelessPid(vid, pid) ||
            IsKnownSteelSeriesWirelessPid(vid, pid) ||
            IsKnownCorsairWirelessPid(vid, pid) ||
            IsKnownHyperXWirelessPid(vid, pid))
        {
            return true;
        }

        // 3. Explicit wireless / 2.4G / receiver / dongle keywords in USB product string
        if (!string.IsNullOrWhiteSpace(productName))
        {
            var n = productName.ToLowerInvariant();

            // Exclude explicitly wired labels unless they also say wireless/2.4g/dongle/receiver
            bool hasRadioKeyword =
                n.Contains("2.4g", StringComparison.Ordinal) ||
                n.Contains("2.4 g", StringComparison.Ordinal) ||
                n.Contains("wireless", StringComparison.Ordinal) ||
                n.Contains("receiver", StringComparison.Ordinal) ||
                n.Contains("transceiver", StringComparison.Ordinal) ||
                n.Contains("dongle", StringComparison.Ordinal) ||
                n.Contains("lightspeed", StringComparison.Ordinal) ||
                n.Contains("hyperspeed", StringComparison.Ordinal) ||
                n.Contains("slipstream", StringComparison.Ordinal) ||
                n.Contains("unifying", StringComparison.Ordinal) ||
                n.Contains("tri-mode", StringComparison.Ordinal) ||
                n.Contains("trimode", StringComparison.Ordinal) ||
                n.Contains("dual-mode", StringComparison.Ordinal) ||
                n.Contains("dual mode", StringComparison.Ordinal) ||
                n.Contains("omni receiver", StringComparison.Ordinal) ||
                n.Contains("nano", StringComparison.Ordinal) ||
                n.Contains("rf ", StringComparison.Ordinal) ||
                n.Contains("air ", StringComparison.Ordinal) ||
                n.Contains("lamzu", StringComparison.Ordinal) ||
                n.Contains("беспровод", StringComparison.Ordinal);

            if (hasRadioKeyword)
                return true;
        }

        return false;
    }

    // === RAZER 90-BYTE FEATURE REPORT PROTOCOL (VID 0x1532) ===

    public static byte[] BuildRazerFeatureRequest(byte commandClass, byte commandId, byte transactionId = 0x1F)
    {
        // Report buffer length 91 (byte 0 = Report ID 0x00, bytes 1..90 = 90-byte Razer packet)
        var buf = new byte[91];
        buf[0] = 0x00; // Report ID
        buf[1] = 0x00; // Status: new command
        buf[2] = transactionId;
        buf[3] = 0x00; // Remaining packets hi
        buf[4] = 0x00; // Remaining packets lo
        buf[5] = 0x00; // Protocol type
        buf[6] = 0x02; // Data size (2 bytes response)
        buf[7] = commandClass; // 0x07 = Power
        buf[8] = commandId;    // 0x80 = GetBatteryLevel, 0x84 = GetChargingStatus

        byte crc = 0;
        for (int i = 3; i <= 88; i++)
            crc ^= buf[i];
        buf[89] = crc;
        return buf;
    }

    public static ParsedBattery ParseRazerBatteryResponse(ReadOnlySpan<byte> battResp, ReadOnlySpan<byte> chargeResp = default)
    {
        // With Report ID prefix at [0]: status is at [1], arg0 at [9], arg1 (level 0..255) at [10]
        if (battResp.Length < 91)
            return default;

        byte status = battResp[1];
        if (status != 0x02) // 0x02 = Command Successful
            return default;

        byte rawLevel = battResp[10];
        int percent = (int)Math.Clamp(Math.Round(rawLevel / 255.0 * 100.0, MidpointRounding.AwayFromZero), 0, 100);

        BatteryStatus battStatus = BatteryStatus.Discharging;
        if (chargeResp.Length >= 91 && chargeResp[1] == 0x02)
        {
            if (chargeResp[10] != 0)
                battStatus = percent >= 100 ? BatteryStatus.Full : BatteryStatus.Charging;
        }

        return new ParsedBattery(percent, battStatus, true);
    }

    // === STEELSERIES WIRELESS PROTOCOL (VID 0x1038) ===

    public static ParsedBattery ParseSteelSeriesArctis7Response(ReadOnlySpan<byte> resp)
    {
        // Arctis 7 / Pro Wireless response to [0x06, 0x18]: byte[2] = 0..100%
        if (resp.Length < 3 || resp[0] != 0x06 || resp[1] != 0x18)
            return default;

        byte val = resp[2];
        if (val > 100) return default;
        return new ParsedBattery(val, BatteryStatus.Discharging, true);
    }

    public static ParsedBattery ParseSteelSeriesNovaResponse(ReadOnlySpan<byte> resp)
    {
        // Arctis 7+ / Nova 7 / Nova 5 response to [0x00, 0xB0]:
        // byte[0] == 0xB0, byte[1] == status (0=offline, 1=charging, 3=online), byte[2] == level (0..4)
        if (resp.Length < 4 || resp[0] != 0xB0)
            return default;

        byte conn = resp[1];
        if (conn == 0) // Headset turned off while dongle plugged in
            return default;

        byte levelRaw = resp[2];
        int pct = levelRaw <= 4
            ? Math.Clamp(levelRaw * 25, 5, 100)
            : Math.Clamp((int)levelRaw, 0, 100);

        var st = conn == 1
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(pct, st, true);
    }

    // === CORSAIR WIRELESS PROTOCOL (VID 0x1B1C) ===

    public static ParsedBattery ParseCorsairVoidResponse(ReadOnlySpan<byte> resp)
    {
        // Corsair Void / HS70 response to [0xC9, 0x64]: byte[0]=0x64, byte[2] = level | (charging ? 0x80 : 0)
        if (resp.Length < 5 || resp[0] != 0x64)
            return default;

        byte raw = resp[2];
        bool charging = (raw & 0x80) != 0;
        int pct = raw & 0x7F;
        if (pct > 100)
            return default;

        var st = charging
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(pct, st, true);
    }

    public static ParsedBattery ParseCorsairSlipstreamResponse(ReadOnlySpan<byte> resp)
    {
        // Corsair Slipstream / HS80 / Virtuoso battery permille response (little-endian uint16 0..1000 at offset 4..5)
        if (resp.Length < 6)
            return default;

        int permille = resp[4] | (resp[5] << 8);
        if (permille < 0 || permille > 1000)
            return default;

        int pct = (int)Math.Clamp(Math.Round(permille / 10.0, MidpointRounding.AwayFromZero), 0, 100);
        return new ParsedBattery(pct, BatteryStatus.Discharging, true);
    }

    // === HYPERX WIRELESS PROTOCOL (VID 0x0951 / 0x03F0) ===

    public static ParsedBattery ParseHyperXCloudAlphaResponse(ReadOnlySpan<byte> resp)
    {
        // Cloud Alpha Wireless response to [0x21, 0xBB, 0x0B]: byte[3] = 0..100%
        if (resp.Length < 4 || resp[0] != 0x21 || resp[1] != 0xBB || resp[2] != 0x0B)
            return default;

        byte pct = resp[3];
        if (pct > 100) return default;
        return new ParsedBattery(pct, BatteryStatus.Discharging, true);
    }

    public static ParsedBattery ParseHyperXCloud2WirelessResponse(ReadOnlySpan<byte> resp)
    {
        // Cloud II Wireless response to [0x06, 0xFF, 0xBB, 0x02]: byte[7] = 0..100%
        if (resp.Length < 8 || resp[0] != 0x06)
            return default;

        byte pct = resp[7];
        if (pct == 0 || pct > 100) return default;
        return new ParsedBattery(pct, BatteryStatus.Discharging, true);
    }

    // === LAMZU AURORA & COMPX CX52850 WIRELESS PROTOCOL (Lamzu, VXE, VGN, ATK, Darmoshark, Attack Shark, Ajazz, Ardor) ===

    public static bool IsCompxOrLamzuFamily(ushort vid, string? productName, string? manufacturer)
    {
        if (vid is CompxVid1 or CompxVid2 or CompxVid3 or LamzuAuroraVid1 or LamzuAuroraVid2 or NordicVid)
            return true;

        if (!string.IsNullOrWhiteSpace(productName) &&
            (productName.Contains("lamzu", StringComparison.OrdinalIgnoreCase) ||
             productName.Contains("aurora", StringComparison.OrdinalIgnoreCase) ||
             productName.Contains("compx", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(manufacturer) &&
            (manufacturer.Contains("lamzu", StringComparison.OrdinalIgnoreCase) ||
             manufacturer.Contains("compx", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Builds the read-only 17-byte CompX CX52850 HID battery query packet:
    /// [0]=0x08 (Report ID), [1]=0x04 (GetBattery), [2..15]=0x00, [16]=0x49 ((0x4D - 0x04) &amp; 0xFF).
    /// </summary>
    public static byte[] BuildCompxBatteryRequest()
    {
        var buf = new byte[17];
        buf[0] = 0x08;
        buf[1] = 0x04;
        buf[16] = 0x49;
        return buf;
    }

    /// <summary>
    /// Parses the 17-byte CompX CX52850 battery response:
    /// [0]=0x08, [1]=0x04, [6]=percent (0..100), [7]=charging (0/1), [8..9]=big-endian mV.
    /// Rejects all-zero sleeping-mouse responses so stale 0% is never shown.
    /// </summary>
    public static ParsedBattery ParseCompxBatteryResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 10 || resp[0] != 0x08 || resp[1] != 0x04)
            return default;

        byte pct = resp[6];
        byte chargingByte = resp[7];
        int voltageMv = (resp[8] << 8) | resp[9];

        if (pct > 100 || chargingByte > 1)
            return default;

        // When the dongle is plugged in while the mouse is powered off or in deep RF sleep,
        // the receiver replies with 0% / 0 charging / 0 mV.
        if (pct == 0 && chargingByte == 0 && voltageMv < 2500)
            return default;

        var status = chargingByte == 1
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(pct, status, true);
    }

    /// <summary>
    /// Builds the read-only 64/65-byte Lamzu Aurora HID feature report battery query (command 0x83).
    /// On Windows HidD_SetFeature, byte[0] is always Report ID (0x00) followed by the 64-byte payload
    /// [0x00, 0x00, 0x02, 0x02, 0x00, 0x83, ...]. Setting unprefixed=true builds the 64-byte/alternate
    /// offset layout where [0]=0x00 (Report ID), [1]=0x00, [2]=0x02, [3]=0x02, [4]=0x00, [5]=0x83.
    /// </summary>
    public static byte[] BuildLamzuAuroraBatteryRequest(int reportLength = 65, bool unprefixed = false)
    {
        int len = Math.Max(reportLength, unprefixed ? 64 : 65);
        var buf = new byte[len];
        if (unprefixed)
        {
            buf[0] = 0x00;
            buf[1] = 0x00;
            buf[2] = 0x02;
            buf[3] = 0x02;
            buf[4] = 0x00;
            buf[5] = 0x83;
        }
        else
        {
            buf[0] = 0x00; // Windows HID Report ID 0
            buf[1] = 0x00;
            buf[2] = 0x00;
            buf[3] = 0x02;
            buf[4] = 0x02;
            buf[5] = 0x00;
            buf[6] = 0x83;
        }
        return buf;
    }

    /// <summary>
    /// Parses the Lamzu Aurora 64/65-byte feature report battery response.
    /// Validates the echoed command signature (0x02, 0x02, 0x00, 0x83) at either Windows ReportID-prefixed
    /// offset (bytes 3..6 -> charging=[7], pct=[8]) or unprefixed offset (bytes 2..5 -> charging=[6], pct=[7]).
    /// </summary>
    public static ParsedBattery ParseLamzuAuroraBatteryResponse(ReadOnlySpan<byte> resp)
    {
        int chargingIdx = -1;
        int pctIdx = -1;

        if (resp.Length >= 9 && resp[3] == 0x02 && resp[4] == 0x02 && resp[6] == 0x83)
        {
            chargingIdx = 7;
            pctIdx = 8;
        }
        else if (resp.Length >= 8 && resp[2] == 0x02 && resp[3] == 0x02 && resp[5] == 0x83)
        {
            chargingIdx = 6;
            pctIdx = 7;
        }
        else
        {
            return default;
        }

        byte chargingByte = resp[chargingIdx];
        byte pct = resp[pctIdx];

        if (chargingByte > 1 || pct > 100)
            return default;

        if (pct == 0 && chargingByte == 0)
            return default;

        var status = chargingByte == 1
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(pct, status, true);
    }

    public static bool IsKnownRazerWirelessPid(ushort vid, ushort pid) => vid == RazerVid && pid is
        0x007B or 0x0083 or 0x0086 or 0x0088 or 0x0090 or 0x0094 or 0x0096 or 0x0099 or
        0x00A4 or 0x00A6 or 0x00AA or 0x00AC or 0x00B2 or 0x00B3 or 0x00B6 or 0x00B7 or
        0x00C0 or 0x00C1 or 0x00C2 or 0x00C3 or 0x00C4 or // Viper V2/V3 Pro, DeathAdder V3 Pro, Basilisk V3 Pro, Orochi V2, Naga V2, HyperPolling Dongle
        0x0258 or 0x0271 or 0x0290 or 0x0295 or           // BlackWidow V3 Mini, DeathStalker V2 Pro Wireless
        0x0528 or 0x0532 or 0x053B or 0x0540 or 0x0555;   // BlackShark V2 Pro, Barracuda X / Pro Wireless

    public static bool IsKnownSteelSeriesWirelessPid(ushort vid, ushort pid) => vid == SteelSeriesVid && pid is
        0x1260 or 0x12AD or 0x12B3 or 0x12C2 or 0x12CD or 0x12D7 or 0x12E0 or 0x12E5 or
        0x1838 or 0x183A or 0x183C or 0x1850 or 0x1852 or 0x1854 or // Aerox 3/5/9, Rival 3, Prime Wireless
        0x2202 or 0x2206 or 0x220A or 0x220E or 0x2232 or 0x223A or 0x2258; // Arctis 7+, Nova 5/7/Pro Wireless

    public static bool IsKnownCorsairWirelessPid(ushort vid, ushort pid) => vid == CorsairVid && pid is
        0x0A14 or 0x0A38 or 0x0A3E or 0x0A41 or 0x0A4E or 0x0A52 or 0x0A55 or 0x0A64 or 0x0A6B or 0x0A73 or 0x0A78 or // Void, HS70, Virtuoso, HS80
        0x1B5E or 0x1B65 or 0x1B7E or 0x1B80 or 0x1B94 or 0x1B96 or 0x1B9C or 0x1BA6; // Slipstream mice/keyboards/dongles

    public static bool IsKnownHyperXWirelessPid(ushort vid, ushort pid) =>
        (vid == HyperXKingstonVid && pid is 0x16C4 or 0x16EA or 0x16EB or 0x1718 or 0x1727 or 0x1743) ||
        (vid == HyperXHpVid && pid is 0x05B7 or 0x0696 or 0x098D or 0x0995 or 0x0B92);
}
