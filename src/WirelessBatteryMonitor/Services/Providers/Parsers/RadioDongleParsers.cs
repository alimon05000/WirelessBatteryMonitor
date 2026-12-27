using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Providers.Parsers;

/// <summary>
/// Pure, unit-testable HID battery protocol builders/parsers and 2.4 GHz radio dongle classifier
/// covering Lamzu, AULA, MCHOSE, 8BitDo, Razer, SteelSeries, Corsair, HyperX, ASUS ROG, Keychron,
/// CompX / Nordic / Telink / Rapoo OEM wireless mice, keyboards, headsets, and gamepads.
/// Strictly excludes purely wired USB peripherals.
/// </summary>
public static class RadioDongleParsers
{
    public const ushort RazerVid = 0x1532;
    public const ushort SteelSeriesVid = 0x1038;
    public const ushort CorsairVid = 0x1B1C;
    public const ushort HyperXKingstonVid = 0x0951;
    public const ushort HyperXHpVid = 0x03F0;
    public const ushort AsusVid = 0x0B05;
    public const ushort EightBitDoVid = 0x2DC8;
    public const ushort KeychronVid = 0x3434;

    // CompX / Lamzu / MCHOSE / AULA / Nordic wireless chipsets
    public const ushort CompxVid1 = 0x25A7;
    public const ushort CompxVid2 = 0x3554;
    public const ushort CompxVid3 = 0x373B;
    public const ushort LamzuAuroraVid1 = 0x373E;
    public const ushort LamzuAuroraVid2 = 0x37B0;
    public const ushort MchoseRealtekVid = 0x5253;
    public const ushort MchoseG3Vid = 0x3837;
    public const ushort MchoseKeyboardVid = 0x41E4;
    public const ushort MchoseV9ProVid = 0x291D;
    public const ushort MchoseG7Vid = 0xA8A5;
    public const ushort ArdorHeadsetVid = 0x3206;
    public const ushort NordicVid = 0x1915;

    // Known dedicated 2.4 GHz wireless dongle silicon/brand Vendor IDs (wireless-only receivers)
    private static readonly HashSet<ushort> DedicatedRadioVendorIds =
    [
        0x25A7, // Compx 2.4G wireless mice/keyboards (VGN/VXE, Ajazz, Attack Shark, Redragon, Ardor, etc.)
        0x3554, // Compx / CX52850 2.4G wireless receivers (Lamzu, AULA F75/F87/F99, VXE, VGN, ATK, Darmoshark, etc.)
        0x373B, // Compx 2.4G wireless dongles (Lamzu, etc.)
        0x373E, // Lamzu Aurora 2.4G / 4K / 8K wireless receivers (Maya X, Paro, Inca, Thorn, Atlantis)
        0x37B0, // Lamzu Aurora 2.4G wireless receivers
        0x5253, // MCHOSE Realtek wireless receivers (A7 / A7 Pro / L7 / K7 Ultra)
        0x41E4, // MCHOSE 2.4G wireless keyboard receivers (G87 / G75 / K99)
        0x1915, // Nordic Semiconductor 2.4G RF dongles (Lamzu, Pulsar, Endgame Gear, Ninjutso, Finalmouse, G-Wolves)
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

        // Explicitly exclude known wired-only or secondary RGB-only companion PIDs under hybrid VIDs
        if (vid == MchoseG3Vid && pid is 0x418C or 0x40A6 or 0x4028 or 0x6008)
            return false;

        // 1. Known wireless-only chipset / dongle Vendor IDs
        if (DedicatedRadioVendorIds.Contains(vid))
            return true;

        // 2. Known brand wireless dongle PIDs
        if (IsKnownRazerWirelessPid(vid, pid) ||
            IsKnownSteelSeriesWirelessPid(vid, pid) ||
            IsKnownCorsairWirelessPid(vid, pid) ||
            IsKnownHyperXWirelessPid(vid, pid) ||
            IsKnown8BitDoWirelessPid(vid, pid) ||
            IsKnownMchoseWirelessPid(vid, pid) ||
            IsKnownAsusRogWirelessPid(vid, pid) ||
            IsArdorEdgeHeadset(vid, pid, productName))
        {
            return true;
        }

        // 3. Explicit wireless / 2.4G / receiver / dongle keywords in USB product string
        if (!string.IsNullOrWhiteSpace(productName))
        {
            var n = productName.ToLowerInvariant();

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
                n.Contains("charging dock", StringComparison.Ordinal) ||
                n.Contains("nano", StringComparison.Ordinal) ||
                n.Contains("rf ", StringComparison.Ordinal) ||
                n.Contains("air ", StringComparison.Ordinal) ||
                n.Contains("lamzu", StringComparison.Ordinal) ||
                (n.Contains("mchose", StringComparison.Ordinal) && !n.Contains("wired", StringComparison.Ordinal)) ||
                n.Contains("8bitdo", StringComparison.Ordinal) && (n.Contains("ultimate", StringComparison.Ordinal) || n.Contains("dock", StringComparison.Ordinal) || n.Contains("adapter", StringComparison.Ordinal)) ||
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
        if (resp.Length < 3 || resp[0] != 0x06 || resp[1] != 0x18)
            return default;

        byte val = resp[2];
        if (val > 100) return default;
        return new ParsedBattery(val, BatteryStatus.Discharging, true);
    }

    public static ParsedBattery ParseSteelSeriesNovaResponse(ReadOnlySpan<byte> resp)
    {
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
        if (resp.Length < 4 || resp[0] != 0x21 || resp[1] != 0xBB || resp[2] != 0x0B)
            return default;

        byte pct = resp[3];
        if (pct > 100) return default;
        return new ParsedBattery(pct, BatteryStatus.Discharging, true);
    }

    public static ParsedBattery ParseHyperXCloud2WirelessResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 8 || resp[0] != 0x06)
            return default;

        byte pct = resp[7];
        if (pct == 0 || pct > 100) return default;
        return new ParsedBattery(pct, BatteryStatus.Discharging, true);
    }

    // === COMPX CX52850 17-BYTE PROTOCOL (Lamzu, VXE, VGN, ATK, Darmoshark, Attack Shark, Ajazz, Ardor, MCHOSE CompX) ===

    public static byte[] BuildCompxBatteryRequest()
    {
        var buf = new byte[17];
        buf[0] = 0x08;
        buf[1] = 0x04;
        buf[16] = 0x49; // (0x4D - 0x04) & 0xFF
        return buf;
    }

    public static ParsedBattery ParseCompxBatteryResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 10 || resp[0] != 0x08 || resp[1] != 0x04)
            return default;

        byte pct = resp[6];
        byte chargingByte = resp[7];
        int voltageMv = (resp[8] << 8) | resp[9];

        if (pct > 100 || chargingByte > 1)
            return default;

        if (pct == 0 && chargingByte == 0 && voltageMv < 2500)
            return default;

        var status = chargingByte == 1
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(pct, status, true);
    }

    // === AULA / MCHOSE / COMPX 20-BYTE KEYBOARD PROTOCOL (Report ID 0x13, Command 0x4A) ===

    /// <summary>
    /// Builds the 20-byte Report ID 0x13 / Command 0x4A wireless keyboard battery query used by
    /// AULA F75/F87/F99/MK75 (3554:FA09), MCHOSE G87/G75/K99 (41E4:2001), and CompX 2.4G keyboards.
    /// Byte 19 holds the modulo-256 sum of bytes 0..18.
    /// </summary>
    public static byte[] BuildCompxKeyboardBatteryRequest(byte subParam = 0x00, bool includeChecksum = true)
    {
        var buf = new byte[20];
        buf[0] = 0x13;
        buf[1] = 0x4A;
        buf[2] = subParam;

        if (includeChecksum)
        {
            int sum = 0;
            for (int i = 0; i < 19; i++)
                sum += buf[i];
            buf[19] = (byte)(sum & 0xFF);
        }

        return buf;
    }

    /// <summary>
    /// Parses the 20-byte Report ID 0x13 / Command 0x4A battery reply:
    /// [0]=0x13, [1]=0x4A, [5]=battery percent (1..100), [6]=power state (0x10 or 0x02 = charging, 0x01/0x00 = discharging).
    /// </summary>
    public static ParsedBattery ParseCompxKeyboardBatteryResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 7 || resp[0] != 0x13 || resp[1] != 0x4A)
            return default;

        byte pct = resp[5];
        byte powerState = resp[6];

        if (pct > 100)
            return default;

        bool charging = powerState is 0x10 or 0x02 || (powerState & 0x10) != 0;
        if (pct == 0 && !charging)
            return default;

        var status = charging
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(pct, status, true);
    }

    // === LAMZU AURORA / ATTACK SHARK R5-R8 / ARBITER 64/65-BYTE FEATURE REPORT PROTOCOL (Command 0x83) ===

    public static byte[] BuildLamzuAuroraBatteryRequest(int reportLength = 65, bool unprefixed = false, byte target = 0x02)
    {
        int len = Math.Max(reportLength, unprefixed ? 64 : 65);
        var buf = new byte[len];
        if (unprefixed)
        {
            buf[0] = 0x00;
            buf[1] = 0x00;
            buf[2] = target;
            buf[3] = 0x02;
            buf[4] = 0x00;
            buf[5] = 0x83;
        }
        else
        {
            buf[0] = 0x00; // Windows HID Report ID 0
            buf[1] = 0x00;
            buf[2] = 0x00;
            buf[3] = target;
            buf[4] = 0x02;
            buf[5] = 0x00;
            buf[6] = 0x83;
        }
        return buf;
    }

    /// <summary>
    /// Detects an explicit 0xA0 ("mouse asleep / RF link idle") reply on the 0x83 feature protocol
    /// (Attack Shark R5 Ultra / R6 / R8, Arbiter Akitsu, LAMZU Maya X).
    /// </summary>
    public static bool IsLamzuAuroraAsleepResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length >= 9 && resp[1] == 0xA0 && resp[4] == 0x02 && resp[6] == 0x83)
            return true;

        if (resp.Length >= 8 && resp[0] == 0xA0 && resp[3] == 0x02 && resp[5] == 0x83)
            return true;

        return false;
    }

    public static ParsedBattery ParseLamzuAuroraBatteryResponse(ReadOnlySpan<byte> resp)
    {
        if (IsLamzuAuroraAsleepResponse(resp))
            return default;

        // 1. Report-ID-prefixed layout (65 bytes on Windows HidD_GetFeature):
        //    [1]=0xA1/0xA2 (or legacy [3]=0x02), [4]=0x02, [6]=0x83, [7..8]=charging/percent pair.
        if (resp.Length >= 9 && resp[4] == 0x02 && resp[6] == 0x83)
        {
            bool hasHeader = resp[1] is 0xA1 or 0xA2;
            bool hasLegacyMarker = resp[3] == 0x02 && resp[1] != 0xA0;
            if (hasHeader || hasLegacyMarker)
            {
                var parsed = DecodeAuroraBatteryPair(resp[7], resp[8]);
                if (parsed.IsValid)
                    return parsed;
            }
        }

        // 2. Unprefixed layout (64 bytes, no leading Report ID):
        //    [0]=0xA1/0xA2 (or legacy [2]=0x02), [3]=0x02, [5]=0x83, [6..7]=charging/percent pair.
        if (resp.Length >= 8 && resp[3] == 0x02 && resp[5] == 0x83)
        {
            bool hasHeader = resp[0] is 0xA1 or 0xA2;
            bool hasLegacyMarker = resp[2] == 0x02 && resp[0] != 0xA0;
            if (hasHeader || hasLegacyMarker)
            {
                var parsed = DecodeAuroraBatteryPair(resp[6], resp[7]);
                if (parsed.IsValid)
                    return parsed;
            }
        }

        return default;
    }

    private static ParsedBattery DecodeAuroraBatteryPair(byte byteA, byte byteB)
    {
        int pct;
        bool charging;

        if (byteA is 0 or 1 && byteB <= 100)
        {
            // Standard layout: [charging (0/1), level (0..100)]
            charging = byteA == 1;
            pct = byteB;
        }
        else if (byteA == 2 && byteB > 1 && byteB <= 100)
        {
            // page83 cable/charging state 2: [charging=2, level (2..100)]
            charging = true;
            pct = byteB;
        }
        else if (byteA <= 100 && byteB is 0 or 1)
        {
            // Swapped layout seen on Attack Shark R5 Ultra firmware revisions: [level (2..100), charging (0/1)]
            pct = byteA;
            charging = byteB == 1;
        }
        else
        {
            return default;
        }

        if (pct == 0 && !charging)
            return default;

        var status = charging
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(pct, status, true);
    }

    // === MCHOSE REALTEK / M-HUB INVERTED FEATURE REPORT PROTOCOL (VID 0x5253 / 0x3837, Report ID 0x11) ===

    /// <summary>
    /// Builds the 65-byte bitwise-inverted Feature Report 0x11 query for MCHOSE Realtek mice (A7 / L7 / K7 / G3 V2 / G7 Max):
    /// [0]=0x11 (Report ID), [1]=0xF9 (~0x06), [2..end]=0xFF (~0x00).
    /// </summary>
    public static byte[] BuildMchoseRealtekBatteryRequest(int reportLength = 65)
    {
        int len = Math.Max(reportLength, 65);
        var buf = new byte[len];
        Array.Fill(buf, (byte)0xFF);
        buf[0] = 0x11;
        buf[1] = 0xF9; // ~0x06
        return buf;
    }

    /// <summary>
    /// Parses the 65-byte MCHOSE Realtek Feature Report 0x11 response:
    /// Strips the first 2 bytes ([0]=Report ID 0x11, [1]=status), XOR-inverts remaining payload with 0xFF,
    /// and reads decrypted byte index 11 (raw index 13) as battery percentage (1..100).
    /// </summary>
    public static ParsedBattery ParseMchoseRealtekBatteryResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 15 || resp[0] != 0x11)
            return default;

        // Verify the payload isn't uninitialized all-0x00 or all-0xFF
        bool anyNonZero = false;
        bool anyNonFF = false;
        for (int i = 2; i < Math.Min(resp.Length, 20); i++)
        {
            if (resp[i] != 0x00) anyNonZero = true;
            if (resp[i] != 0xFF) anyNonFF = true;
        }
        if (!anyNonZero || !anyNonFF)
            return default;

        byte decryptedPct = (byte)(resp[13] ^ 0xFF); // decrypted[11] after stripping first 2 header bytes
        if (decryptedPct == 0 || decryptedPct > 100)
            return default;

        byte decryptedCharge = (byte)(resp[14] ^ 0xFF);
        bool charging = decryptedCharge == 1;

        var status = charging
            ? (decryptedPct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(decryptedPct, status, true);
    }

    // === MCHOSE HEADSET PROTOCOLS ===
    // 1) C-Media 0x55 0x65 (V9 Turbo+ 3837:600A, V9 Turbo 3837:6009/600D, V9 Pro 291D:385D / 0D8C:0343, S9/X9 3837:6008/6045)
    // 2) Bestechnic 0x55 0xAA (V9 Pro 2 3837:6011, R9 3837:6013 — UsagePage 0xFF07 / Usage 0x0222)

    /// <summary>
    /// Builds the 64-byte Bestechnic M-HUB audio battery query for MCHOSE V9 Pro 2 (3837:6011) / R9 (3837:6013):
    /// [0]=0x55 (Report ID), [1]=0xAA (Start), [2]=0x01 (Ver), [3]=0x00 (Flags), [4]=0x01 (Len),
    /// [5]=0x00, [6]=0x01 (Request), [7]=0x0B (Read Battery), rest 0x00.
    /// </summary>
    public static byte[] BuildMchoseBestechnicBatteryRequest(int reportLength = 64)
    {
        int len = Math.Max(reportLength, 64);
        var buf = new byte[len];
        buf[0] = 0x55;
        buf[1] = 0xAA;
        buf[2] = 0x01;
        buf[3] = 0x00;
        buf[4] = 0x01;
        buf[5] = 0x00;
        buf[6] = 0x01;
        buf[7] = 0x0B;
        return buf;
    }

    /// <summary>
    /// Validates the Bestechnic / M-HUB 0xAA audio frame XOR checksum (frame starts at 0xAA after Report ID 0x55).
    /// </summary>
    public static bool IsMchoseBestechnicChecksumValid(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 8)
            return false;

        byte flags = frame[2];
        byte length = frame[3];
        if (length < 1 || frame.Length < 7 + length)
            return false;

        int checksumIndex = 7 + length - 1;
        byte xor = (byte)(flags ^ length ^ frame[4] ^ frame[5] ^ frame[6]);
        for (int i = 7; i < checksumIndex; i++)
            xor ^= frame[i];

        byte expected = (flags & 0x01) != 0 ? xor : (byte)0;
        return frame[checksumIndex] == expected;
    }

    /// <summary>
    /// Parses MCHOSE Bestechnic 0x55 0xAA battery reply (msg 0x0001 / sub 0x0B) or notification (msg 0x0004 / sub 0x22).
    /// Returns IsHeadsetAsleep = true when the dongle replies cleanly with presence byte == 0 (headset powered off / sleeping).
    /// </summary>
    public static (ParsedBattery Battery, bool IsHeadsetAsleep) ParseMchoseBestechnicBatteryResponse(ReadOnlySpan<byte> report)
    {
        if (report.Length < 10 || report[0] != 0x55)
            return (default, false);

        var f = report[1..];
        if (f[0] != 0xAA || f[1] != 0x01 || f[4] != 0x00)
            return (default, false);

        bool isReply = f[5] == 0x01 && f[6] == 0x0B;
        bool isNotify = f[5] == 0x04 && f[6] == 0x22;
        if (!isReply && !isNotify)
            return (default, false);

        if (f[3] < 3 || !IsMchoseBestechnicChecksumValid(f))
            return (default, false);

        // Body starts at f[7] (report[8]): [0] = presence (0 = off/asleep), [1] = (charging << 7) | percent
        byte presence = f[7];
        if (presence == 0)
            return (default, true);

        byte rawLevel = f[8];
        int pct = rawLevel & 0x7F;
        if (pct > 100)
            return (default, false);

        bool charging = (rawLevel & 0x80) != 0;
        var status = charging
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return (new ParsedBattery(pct, status, true), false);
    }

    /// <summary>
    /// Builds the 64-byte interrupt query for C-Media MCHOSE wireless headsets (UsagePage 0xFF90 / Usage 0x0001):
    /// [0]=0x55, [1]=0x65, [2]=0x01, rest 0x00.
    /// </summary>
    public static byte[] BuildMchoseHeadsetBatteryRequest(int reportLength = 64)
    {
        int len = Math.Max(reportLength, 64);
        var buf = new byte[len];
        if (len >= 65)
        {
            buf[0] = 0x00;
            buf[1] = 0x55;
            buf[2] = 0x65;
            buf[3] = 0x01;
        }
        else
        {
            buf[0] = 0x55;
            buf[1] = 0x65;
            buf[2] = 0x01;
        }
        return buf;
    }

    /// <summary>
    /// Parses MCHOSE V9 Turbo+ / V9 Pro / X9 C-Media reply: [0]=0x55, [1]=0x65, [2]=percent (1..100), [3]=status.
    /// Status byte 0x1A = asleep/unavailable; 0x02 = discharging; 0x00/0x03 = charging; 0x04 = full.
    /// </summary>
    public static ParsedBattery ParseMchoseHeadsetBatteryResponse(ReadOnlySpan<byte> resp)
    {
        int off = -1;
        if (resp.Length >= 4 && resp[0] == 0x55 && resp[1] == 0x65)
            off = 0;
        else if (resp.Length >= 5 && resp[0] == 0x00 && resp[1] == 0x55 && resp[2] == 0x65)
            off = 1;
        else
            return default;

        byte pct = resp[off + 2];
        byte statusByte = resp[off + 3];

        // 55 65 00 1A = degraded link / headset asleep (never report as 0% or charging!)
        if (statusByte == 0x1A || pct == 0 || pct > 100)
            return default;

        var status = statusByte switch
        {
            0x04 => BatteryStatus.Full,
            0x00 or 0x03 => pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging,
            _ => BatteryStatus.Discharging
        };

        return new ParsedBattery(pct, status, true);
    }

    // === MCHOSE 4D-FRAME MOUSE PROTOCOL (VID 0x3837: K7 Ultra, K7 V2 Ultra+, A5 V3, A7 V3) ===

    /// <summary>
    /// Builds the 64-byte 0x4D Device Info query (Cmd 0x0900) with XOR checksum over bytes [2..7].
    /// </summary>
    public static byte[] BuildMchose4DMouseBatteryRequest(int reportLength = 64)
    {
        int len = Math.Max(reportLength, 64);
        var buf = new byte[len];
        buf[0] = 0x4D; // Report ID
        buf[1] = 0x01; // Version
        buf[2] = 0x00; // Flags
        buf[3] = 0x00; // Data len
        buf[4] = 0x00; // Cmd lo (0x0900)
        buf[5] = 0x09; // Cmd hi (0x0900)
        buf[6] = 0x00; // BizCode
        buf[7] = 0x01; // Sequence
        byte xor = 0;
        for (int i = 2; i <= 7; i++) xor ^= buf[i];
        buf[8] = xor;
        return buf;
    }

    public static ParsedBattery ParseMchose4DMouseBatteryResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 21 || resp[0] != 0x4D || resp[4] != 0x00 || resp[5] != 0x09)
            return default;

        // Busy / waking frame has data[0] (resp[8]) == 0xFF
        if (resp[8] == 0xFF)
            return default;

        byte connected = resp[18];
        byte charging = resp[19];
        byte pct = resp[20];

        if (connected == 0 || pct == 0 || pct > 100)
            return default;

        var status = charging == 1
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(pct, status, true);
    }

    // === MCHOSE G7 2.4G MOUSE PROTOCOL (VID 0xA8A5, PID 0x2255, 65-byte Interrupt) ===

    public static byte[] BuildMchoseG7BatteryRequest(int reportLength = 65)
    {
        int len = Math.Max(reportLength, 65);
        var buf = new byte[len];
        buf[0] = 0x00;
        buf[1] = 0x55;
        buf[2] = 0x30;
        buf[3] = 0xA5;
        buf[4] = 0x0B;
        buf[5] = 0x2E;
        buf[6] = 0x01;
        buf[7] = 0x01;
        buf[8] = 0x01;
        return buf;
    }

    public static ParsedBattery ParseMchoseG7BatteryResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 10 || resp[1] != 0xAA || resp[2] != 0x30)
            return default;

        byte pct = resp[9];
        if (pct == 0 || pct > 100)
            return default;

        return new ParsedBattery(pct, BatteryStatus.Discharging, true);
    }

    public static bool IsMchoseHeadset(ushort vid, ushort pid, string? productName)
    {
        if (vid == MchoseG3Vid && pid is 0x6009 or 0x600A or 0x600B or 0x600C or 0x600D or 0x6011 or 0x6013 or 0x6045)
            return true;

        if (vid == MchoseV9ProVid && pid == 0x385D)
            return true;

        if (vid == 0x0D8C && pid == 0x0343 &&
            !string.IsNullOrWhiteSpace(productName) &&
            productName.Contains("mchose", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(productName))
        {
            var n = productName.ToLowerInvariant();
            if (n.Contains("mchose", StringComparison.Ordinal) &&
                (n.Contains("v9", StringComparison.Ordinal) ||
                 n.Contains("s9", StringComparison.Ordinal) ||
                 n.Contains("x9", StringComparison.Ordinal) ||
                 n.Contains("r9", StringComparison.Ordinal) ||
                 n.Contains("g9", StringComparison.Ordinal) ||
                 n.Contains("headset", StringComparison.Ordinal) ||
                 n.Contains("headphone", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsMchose4DMousePid(ushort vid, ushort pid) =>
        vid == MchoseG3Vid && pid is 0x1001 or 0x1014 or 0x1016 or 0x1018 or 0x101C or 0x101D;

    // === 8BITDO WIRELESS PROTOCOL (VID 0x2DC8 — Ultimate 2.4G / Ultimate 2 / 2C / Pro 2 + Dock) ===

    public static byte[] Build8BitDoStatusRequest(int reportLength = 64, bool shortMode = false)
    {
        int len = Math.Max(reportLength, 8);
        var buf = new byte[len];
        buf[0] = 0x81;
        if (shortMode)
        {
            buf[1] = 0x05;
        }
        else
        {
            buf[1] = 0x04;
            buf[2] = 0x21;
            buf[3] = 0x01;
            buf[4] = 0x00;
            buf[5] = 0x00;
            buf[6] = 0x06;
        }
        return buf;
    }

    public static ParsedBattery Parse8BitDoConfigResponse(ReadOnlySpan<byte> resp)
    {
        // Vendor reply starts with [0]=0x02, [1]=0x04/0x05/0x22; byte 18 holds battery % (1..100)
        if (resp.Length < 19 || resp[0] != 0x02 || resp[1] is not (0x04 or 0x05 or 0x22))
            return default;

        byte pct = resp[18];
        if (pct == 0 || pct > 100)
            return default;

        return new ParsedBattery(pct, BatteryStatus.Discharging, true);
    }

    public static ParsedBattery Parse8BitDoInputReport(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 12)
            return default;

        // 1. SDL_hidapi_8bitdo enhanced state packet (Report ID 0x04 USB/2.4G, 0x01 BT, or 0x03):
        //    byte[14]: bit 7 = charging, bits 0..6 = battery percent (1..100; 100 = full).
        if (resp.Length >= 15 && resp[0] is 0x04 or 0x01 or 0x03)
        {
            byte raw = resp[14];
            bool charging = (raw & 0x80) != 0;
            int pct = raw & 0x7F;
            if (pct >= 1 && pct <= 100)
            {
                var st = pct == 100
                    ? BatteryStatus.Full
                    : (charging ? BatteryStatus.Charging : BatteryStatus.Discharging);
                return new ParsedBattery(pct, st, true);
            }
        }

        // 2. Legacy 12-byte 8BitDo Report ID 0x01: byte[11] = battery 1..100
        if (resp[0] == 0x01)
        {
            byte pct = resp[11];
            if (pct >= 1 && pct <= 100)
                return new ParsedBattery(pct, BatteryStatus.Discharging, true);
        }

        return default;
    }

    // === ASUS ROG / TUF WIRELESS PROTOCOL (VID 0x0B05 — Harpe Ace, Keris, Gladius, Chakram, Azoth, Omni) ===

    public static byte[] BuildAsusRogBatteryRequest(int reportLength = 65, byte reportId = 0x00)
    {
        int len = Math.Max(reportLength, 64);
        var buf = new byte[len];
        if (len >= 65)
        {
            buf[0] = reportId;
            buf[1] = 0x12;
            buf[2] = 0x07;
        }
        else
        {
            buf[0] = 0x12;
            buf[1] = 0x07;
        }
        return buf;
    }

    public static ParsedBattery ParseAsusRogBatteryResponse(ReadOnlySpan<byte> resp)
    {
        int baseOffset = -1;
        if (resp.Length >= 12 && resp[1] == 0x12 && resp[2] == 0x07)
            baseOffset = 0; // Report ID at [0], 0x12 at [1], 0x07 at [2] -> pct at [5]
        else if (resp.Length >= 11 && resp[0] == 0x12 && resp[1] == 0x07)
            baseOffset = -1; // Unprefixed: 0x12 at [0], 0x07 at [1] -> pct at [4]
        else
            return default;

        int pctIdx = baseOffset + 5;
        int chargeIdx = baseOffset + 10;
        if (pctIdx < 0 || pctIdx >= resp.Length)
            return default;

        byte raw = resp[pctIdx];
        if (raw == 0 || raw > 100)
            return default;

        // Some older ROG mice report 1..4 steps instead of 0..100%; normalize 1..4 -> 25..100%
        int pct = raw <= 4 ? raw * 25 : raw;
        bool charging = chargeIdx >= 0 && chargeIdx < resp.Length && resp[chargeIdx] == 1;

        var status = charging
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(pct, status, true);
    }

    // === KEYCHRON WIRELESS PROTOCOL (VID 0x3434 — QMK Raw HID 0xA4 & Feature Report 0x52) ===

    public static byte[] BuildKeychronRawHidBatteryRequest(int reportLength = 33)
    {
        int len = Math.Max(reportLength, 32);
        var buf = new byte[len];
        if (len >= 33)
            buf[1] = 0xA4; // Report ID 0x00 at [0], command 0xA4 at [1]
        else
            buf[0] = 0xA4;
        return buf;
    }

    public static ParsedBattery ParseKeychronRawHidBatteryResponse(ReadOnlySpan<byte> resp)
    {
        int off = -1;
        if (resp.Length >= 6 && resp[1] == 0xA4) off = 1;
        else if (resp.Length >= 5 && resp[0] == 0xA4) off = 0;
        else return default;

        byte pct = resp[off + 1];
        byte state = resp[off + 4]; // 0=discharging, 1=charging, 2=full
        if (pct == 0 || pct > 100 || state > 2)
            return default;

        var status = state switch
        {
            1 => BatteryStatus.Charging,
            2 => BatteryStatus.Full,
            _ => BatteryStatus.Discharging
        };

        return new ParsedBattery(pct, status, true);
    }

    public static ParsedBattery ParseKeychronFeature52Response(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 6 || resp[0] != 0x52)
            return default;

        byte pct = resp[1];
        byte chargingByte = resp[4];
        if (pct == 0 || pct > 100 || chargingByte > 1)
            return default;

        var status = chargingByte == 1
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(pct, status, true);
    }

    // === KNOWN WIRELESS BRAND PID TABLES ===

    public static bool IsKnownRazerWirelessPid(ushort vid, ushort pid) => vid == RazerVid && pid is
        0x007B or 0x0083 or 0x0086 or 0x0088 or 0x0090 or 0x0094 or 0x0096 or 0x0099 or
        0x00A4 or 0x00A6 or 0x00AA or 0x00AC or 0x00B2 or 0x00B3 or 0x00B6 or 0x00B7 or
        0x00C0 or 0x00C1 or 0x00C2 or 0x00C3 or 0x00C4 or
        0x0258 or 0x0271 or 0x0290 or 0x0295 or
        0x0528 or 0x0532 or 0x053B or 0x0540 or 0x0555;

    public static bool IsKnownSteelSeriesWirelessPid(ushort vid, ushort pid) => vid == SteelSeriesVid && pid is
        0x1260 or 0x12AD or 0x12B3 or 0x12C2 or 0x12CD or 0x12D7 or 0x12E0 or 0x12E5 or
        0x1838 or 0x183A or 0x183C or 0x1850 or 0x1852 or 0x1854 or
        0x2202 or 0x2206 or 0x220A or 0x220E or 0x2232 or 0x223A or 0x2258;

    public static bool IsKnownCorsairWirelessPid(ushort vid, ushort pid) => vid == CorsairVid && pid is
        0x0A14 or 0x0A38 or 0x0A3E or 0x0A41 or 0x0A4E or 0x0A52 or 0x0A55 or 0x0A64 or 0x0A6B or 0x0A73 or 0x0A78 or
        0x1B5E or 0x1B65 or 0x1B7E or 0x1B80 or 0x1B94 or 0x1B96 or 0x1B9C or 0x1BA6;

    public static bool IsKnownHyperXWirelessPid(ushort vid, ushort pid) =>
        (vid == HyperXKingstonVid && pid is 0x16C4 or 0x16EA or 0x16EB or 0x1718 or 0x1727 or 0x1743) ||
        (vid == HyperXHpVid && pid is 0x05B7 or 0x0696 or 0x098D or 0x0995 or 0x0B92);

    public static bool IsKnown8BitDoWirelessPid(ushort vid, ushort pid) => vid == EightBitDoVid && pid is
        0x202F or
        0x3016 or 0x3017 or 0x3018 or 0x3019 or 0x301A or 0x301B or 0x301C or 0x301D or 0x301E or 0x301F or 0x3020 or 0x3026 or
        0x3106 or 0x3107 or 0x3109 or 0x310A or 0x310B or
        0x6000 or 0x6001 or 0x6003 or 0x6006 or 0x6007 or 0x6009 or 0x6011 or 0x6012 or 0x6013 or
        0x6100 or 0x6101 or 0x6106 or 0x6109;

    public static bool IsKnownMchoseWirelessPid(ushort vid, ushort pid) =>
        vid is MchoseRealtekVid or MchoseKeyboardVid ||
        (vid == MchoseG3Vid && pid is not (0x418C or 0x40A6 or 0x4028 or 0x6008)) ||
        (vid == MchoseV9ProVid && pid == 0x385D) ||
        (vid == MchoseG7Vid && pid == 0x2255);

    public static bool IsKnownAsusRogWirelessPid(ushort vid, ushort pid) => vid == AsusVid && pid is
        0x18E5 or 0x1958 or 0x197D or 0x197F or 0x1994 or 0x19B6 or 0x1A1E or 0x1A30 or
        0x1A68 or 0x1A6A or 0x1A8B or 0x1ACE or 0x1B08 or 0x1B10 or 0x1B46 or 0x1B48;

    public static bool IsArdorEdgeHeadset(ushort vid, ushort pid, string? productName)
    {
        if (vid == ArdorHeadsetVid && pid is 0x0861 or 0x0871 or 0x0881)
            return true;

        return !string.IsNullOrWhiteSpace(productName) &&
               productName.Contains("edge wireless", StringComparison.OrdinalIgnoreCase);
    }

    public static string? TryGetKnownModelName(ushort vid, ushort pid)
    {
        if (vid == LamzuAuroraVid1)
        {
            return pid switch
            {
                0x0047 or 0x0046 => "Attack Shark R5 Ultra",
                0x0022 or 0x0021 => "Attack Shark R6",
                0x003B or 0x003A => "Attack Shark R8",
                0x000A or 0x0009 => "Arbiter Studio Akitsu",
                0x0039 or 0x0038 => "Arbiter Studio Akitsu 3950",
                0x0067 or 0x0066 => "Arbiter Studio Akitsu Medium",
                0x006B or 0x006A => "CRDRAKO KO-ONE",
                0x0033 or 0x0032 => "LunaFury LUNA33",
                0x0084 or 0x0054 => "LunaFury TYPE33",
                0x001E or 0x001C or 0x0016 or 0x001D => "LAMZU Maya X",
                _ => null
            };
        }

        if (vid == ArdorHeadsetVid)
        {
            return pid switch
            {
                0x0881 => "ARDOR Edge Wireless White",
                0x0871 => "ARDOR Edge Wireless Black",
                0x0861 => "ARDOR Edge Wireless",
                _ => null
            };
        }

        return null;
    }
}
