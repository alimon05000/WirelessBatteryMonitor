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

    // Ajazz / SONiX / Semico / EVision / Rongyuan / I-CHIP wireless keyboard & mouse chipsets
    public const ushort AppleSharedDongleVid = 0x05AC;
    public const ushort SonixVid = 0x0C45;
    public const ushort SemicoVid = 0x1A2C;
    public const ushort EvisionVid = 0x320F;
    public const ushort RongyuanAjazzVid = 0x3151;
    public const ushort SinoWealthVid = 0x258A;
    public const ushort IchipVid = 0x056D;
    public const ushort AjazzAj179DongleVid = 0x249A;
    public const ushort AjazzAj179CableVid = 0x248A;
    public const ushort AjazzAj200pVid = 0x363C;

    /// <summary>
    /// Lightweight HID collection descriptor used for interface-aware wireless dongle classification (unit-testable).
    /// </summary>
    public readonly record struct HidInterfaceDescriptor(
        ushort UsagePage,
        ushort Usage,
        ushort InputReportLength,
        ushort OutputReportLength,
        ushort FeatureReportLength,
        int? InterfaceNumber = null);

    /// <summary>
    /// Extracts the USB composite interface number (e.g., <c>MI_03</c> -&gt; <c>3</c>) from a Windows HID path or PnP InstanceId.
    /// </summary>
    public static int? ParseUsbInterfaceNumber(string? pathOrInstanceId)
    {
        if (string.IsNullOrWhiteSpace(pathOrInstanceId))
            return null;

        int idx = pathOrInstanceId.IndexOf("mi_", StringComparison.OrdinalIgnoreCase);
        if (idx < 0 || idx + 5 > pathOrInstanceId.Length)
            return null;

        var hex = pathOrInstanceId.AsSpan(idx + 3, 2);
        return int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int iface)
            ? iface
            : null;
    }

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
        => IsRadio24GhzPeripheral(vid, pid, productName, manufacturer, interfaces: null);

    /// <summary>
    /// Interface-aware 2.4 GHz wireless peripheral detector. Inspects HID collections on shared VIDs
    /// (such as 05AC:024F, 0C45:*, 1A2C:*, 320F:*, 258A:*) so wired Apple/QMK/office keyboards are never misclassified.
    /// </summary>
    public static bool IsRadio24GhzPeripheral(
        ushort vid,
        ushort pid,
        string? productName,
        string? manufacturer,
        IReadOnlyList<HidInterfaceDescriptor>? interfaces)
    {
        if (vid == 0 || pid == 0)
            return false;

        // Explicitly exclude known wired-only or secondary RGB-only companion PIDs under hybrid VIDs
        if (vid == MchoseG3Vid && pid is 0x418C or 0x40A6 or 0x4028 or 0x6008)
            return false;

        // Explicitly exclude known wired-only Rongyuan cable mice (no battery reporting on cable)
        if (IsKnownRongyuanWiredMousePid(vid, pid))
            return false;

        // 0. Shared Apple VID:PID (05AC:024F) — reused by AJAZZ AK820 MAX, AULA F108 Pro / F99 MAX, MCHOSE K87/K99
        //    AND also by real wired Apple keyboards & wired QMK keyboards (which put FF60:0061 on MI_01, not MI_03).
        if (vid == AppleSharedDongleVid && pid == 0x024F)
        {
            if (interfaces is not null)
                return HasSonix05AcWirelessLayout(interfaces) || HasBy05AcWirelessLayout(interfaces);

            return HasExplicitWirelessKeyword(productName);
        }

        // 1. Known wireless-only chipset / dongle Vendor IDs
        if (DedicatedRadioVendorIds.Contains(vid))
            return true;

        // 2. Known brand wireless dongle PIDs (with strict collection checks on hybrid VIDs when descriptors are provided)
        if (IsKnownRazerWirelessPid(vid, pid) ||
            IsKnownSteelSeriesWirelessPid(vid, pid) ||
            IsKnownCorsairWirelessPid(vid, pid) ||
            IsKnownHyperXWirelessPid(vid, pid) ||
            IsKnown8BitDoWirelessPid(vid, pid) ||
            IsKnownMchoseWirelessPid(vid, pid) ||
            IsKnownAsusRogWirelessPid(vid, pid) ||
            IsArdorEdgeHeadset(vid, pid, productName) ||
            IsAjazzMousePid(vid, pid))
        {
            return true;
        }

        // 2b. SONiX wireless keyboard dongles (AJAZZ AK820 Pro / MAX / Max Plus / AK980 V2, AULA, Epomaker, etc.)
        if (IsKnownSonixKeyboardPid(vid, pid))
        {
            if (interfaces is null)
                return true;

            if (vid == SonixVid && pid == 0xFEFC)
                return HasSonixFefcCollection(interfaces);

            return HasSonixRawHidCollection(vid, pid, interfaces);
        }

        // 2c. Semico tri-mode keyboards (AJAZZ AK820 Max Plus 1A2C:8FFF / A036, Attack Shark X98 1A2C:8FFF / A034)
        if (IsSemicoKeyboardPid(vid, pid))
        {
            return interfaces is null || HasSemicoCollection(interfaces);
        }

        // 2d. EVision / Telink wireless keyboards & mice (AJAZZ AK992 320F:50C3, 320F:5088, 320F:5055 tri-mode cable, 320F:2275/226F)
        if (IsEvisionKeyboardPid(vid, pid) || IsEvisionMousePid(vid, pid))
        {
            return interfaces is null || HasEvisionCollection(interfaces);
        }

        if (vid == EvisionVid && pid == 0x5055 && IsKnownEvisionCableProduct(productName))
        {
            return interfaces is null || HasEvisionCollection(interfaces);
        }

        // 2e. Rongyuan (RY) dual-slot 2.4G receivers (AJAZZ keyboards & AJ159/AJ179 mice, Akko, MonsGeek, Attack Shark)
        if (IsKnownRongyuanReceiverPid(vid, pid) ||
            (vid == RongyuanAjazzVid && interfaces is not null && HasRongyuanControlCollection(interfaces)))
        {
            return interfaces is null || HasRongyuanControlCollection(interfaces);
        }

        // 2f. BY / CompX 20-byte wireless keyboard receivers on SINO WEALTH (258A) & 379A (never wired 258A:010C!)
        if (IsKnownByKeyboardReceiverPid(vid, pid))
        {
            return interfaces is null || HasBy20ByteCollection(interfaces);
        }

        // 2g. I-CHIP 2.4G wireless keyboard receiver (056D:C077)
        if (IsIchipKeyboardPid(vid, pid))
        {
            return interfaces is null || HasIchipCollection(interfaces);
        }

        // 3. Explicit wireless / 2.4G / receiver / dongle keywords in USB product string
        if (HasExplicitWirelessKeyword(productName))
            return true;

        // 4. Explicit Ajazz wireless keyboard model names (excluding explicitly wired units)
        if (!string.IsNullOrWhiteSpace(productName))
        {
            var n = productName.ToLowerInvariant();
            if (!n.Contains("wired", StringComparison.Ordinal) &&
                (n.Contains("ajazz", StringComparison.Ordinal) ||
                 n.Contains("ak820", StringComparison.Ordinal) ||
                 n.Contains("ak992", StringComparison.Ordinal) ||
                 n.Contains("ak980", StringComparison.Ordinal) ||
                 n.Contains("ak870", StringComparison.Ordinal) ||
                 n.Contains("ak966", StringComparison.Ordinal) ||
                 n.Contains("ak832", StringComparison.Ordinal) ||
                 n.Contains("ak680", StringComparison.Ordinal) ||
                 n.Contains("ak650", StringComparison.Ordinal) ||
                 n.Contains("ak35", StringComparison.Ordinal) ||
                 n.Contains("k870t", StringComparison.Ordinal) ||
                 n.Contains("k620t", StringComparison.Ordinal)))
            {
                // Require either a tri-mode/wireless model marker or a known vendor battery collection
                bool modelIsWireless =
                    n.Contains("pro", StringComparison.Ordinal) ||
                    n.Contains("max", StringComparison.Ordinal) ||
                    n.Contains("ak992", StringComparison.Ordinal) ||
                    n.Contains("ak980", StringComparison.Ordinal) ||
                    n.Contains("ak870", StringComparison.Ordinal) ||
                    n.Contains("ak966", StringComparison.Ordinal) ||
                    n.Contains("ak832", StringComparison.Ordinal) ||
                    n.Contains("ak650", StringComparison.Ordinal) ||
                    n.Contains("ak35", StringComparison.Ordinal) ||
                    n.Contains("k870t", StringComparison.Ordinal) ||
                    n.Contains("k620t", StringComparison.Ordinal) ||
                    n.Contains("aj159", StringComparison.Ordinal) ||
                    n.Contains("aj179", StringComparison.Ordinal) ||
                    n.Contains("aj199", StringComparison.Ordinal) ||
                    n.Contains("aj200", StringComparison.Ordinal);

                if (modelIsWireless || (interfaces is not null && HasAnyWirelessKeyboardVendorCollection(interfaces)))
                    return true;
            }
        }

        return false;
    }

    private static bool HasExplicitWirelessKeyword(string? productName)
    {
        if (string.IsNullOrWhiteSpace(productName))
            return false;

        var n = productName.ToLowerInvariant();
        if (n.Contains("wired", StringComparison.Ordinal) &&
            !n.Contains("wireless", StringComparison.Ordinal) &&
            !n.Contains("2.4g", StringComparison.Ordinal))
        {
            return false;
        }

        return
            n.Contains("2.4g", StringComparison.Ordinal) ||
            n.Contains("2.4 g", StringComparison.Ordinal) ||
            n.Contains("2.4 wireless", StringComparison.Ordinal) ||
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
            (n.Contains("8bitdo", StringComparison.Ordinal) && (n.Contains("ultimate", StringComparison.Ordinal) || n.Contains("dock", StringComparison.Ordinal) || n.Contains("adapter", StringComparison.Ordinal))) ||
            n.Contains("беспровод", StringComparison.Ordinal);
    }

    public static bool HasSonix05AcWirelessLayout(IReadOnlyList<HidInterfaceDescriptor> interfaces) =>
        interfaces.Any(c =>
            c.InterfaceNumber == 3 &&
            c.UsagePage == 0xFF60 &&
            c.Usage == 0x0061 &&
            c.InputReportLength == 33 &&
            c.OutputReportLength == 33);

    public static bool HasBy05AcWirelessLayout(IReadOnlyList<HidInterfaceDescriptor> interfaces) =>
        interfaces.Any(c =>
            c.InterfaceNumber == 1 &&
            c.UsagePage == 0xFF02 &&
            c.Usage == 0x0002 &&
            c.InputReportLength == 20 &&
            c.OutputReportLength == 20) &&
        interfaces.Any(c =>
            c.InterfaceNumber == 1 &&
            c.UsagePage == 0xFF04 &&
            c.Usage == 0x0002 &&
            c.FeatureReportLength > 0);

    public static bool HasSonixRawHidCollection(ushort vid, ushort pid, IReadOnlyList<HidInterfaceDescriptor> interfaces)
    {
        if (vid == SonixVid && pid is 0x8009 or 0x800A or 0x8039)
        {
            return interfaces.Any(c =>
                (c.UsagePage == 0xFF13 && c.FeatureReportLength >= 64) ||
                (c.UsagePage is 0xFF68 or 0xFF60 && c.Usage == 0x0061 && c.InputReportLength is 33 or 65 && c.OutputReportLength is 33 or 65));
        }

        bool allow65 = vid == SonixVid && pid is 0xFDFD or 0xFEFE or 0xFEFD or 0xFEF9 or 0xFEFA;
        bool requireIface3Or4 = (vid == AppleSharedDongleVid && pid == 0x024F) ||
                                (vid == SonixVid && pid is 0xFDFD or 0xFEFE or 0xFEFD or 0xFEF9 or 0xFEFA);

        return interfaces.Any(c =>
            IsAjazzAk820ProAlternateReceiverCollection(vid, pid, c) ||
            ((!requireIface3Or4 || (vid == AppleSharedDongleVid ? c.InterfaceNumber == 3 : c.InterfaceNumber is null or 3 or 4)) &&
             (c.UsagePage == 0xFF60 || (vid == SonixVid && c.UsagePage == 0xFF59)) &&
             c.Usage == 0x0061 &&
             c.InputReportLength == c.OutputReportLength &&
             (c.OutputReportLength == 33 || (allow65 && c.OutputReportLength == 65))));
    }

    /// <summary>
    /// Accepts the AK820 Pro receiver's alternate vendor collection when it supports the
    /// short GET_DEVICE_INFO exchange. Large RGB or screen report collections are excluded.
    /// </summary>
    public static bool IsAjazzAk820ProAlternateReceiverCollection(ushort vid, ushort pid, HidInterfaceDescriptor c) =>
        vid == SonixVid && pid == 0xFDFD &&
        c.InterfaceNumber is null or 2 or 3 or 4 &&
        c.UsagePage == 0xFF68 && c.Usage == 0x0061 &&
        c.InputReportLength == 65 && c.OutputReportLength == 65;

    public static bool HasSonixFefcCollection(IReadOnlyList<HidInterfaceDescriptor> interfaces) =>
        interfaces.Any(c =>
            c.UsagePage == 0xFF80 &&
            c.Usage == 0x0001 &&
            c.InputReportLength == 33 &&
            c.OutputReportLength == 33);

    public static bool HasSemicoCollection(IReadOnlyList<HidInterfaceDescriptor> interfaces) =>
        interfaces.Any(c =>
            c.InterfaceNumber is null or 0 &&
            c.UsagePage == 0xFF02 &&
            c.Usage == 0x0002 &&
            c.InputReportLength == 65 &&
            c.OutputReportLength == 65);

    public static bool HasEvisionCollection(IReadOnlyList<HidInterfaceDescriptor> interfaces) =>
        interfaces.Any(c =>
            c.UsagePage == 0xFF1C &&
            c.Usage == 0x0092 &&
            c.InputReportLength >= 32 &&
            c.OutputReportLength >= 32);

    public static bool HasRongyuanControlCollection(IReadOnlyList<HidInterfaceDescriptor> interfaces) =>
        interfaces.Any(c =>
            c.InterfaceNumber is null or 2 &&
            c.UsagePage == 0xFFFF &&
            c.Usage == 0x0002 &&
            c.FeatureReportLength >= 7);

    public static bool HasBy20ByteCollection(IReadOnlyList<HidInterfaceDescriptor> interfaces) =>
        interfaces.Any(c =>
            c.UsagePage is 0xFF02 or 0xFF04 &&
            c.Usage == 0x0002 &&
            c.InputReportLength == 20 &&
            c.OutputReportLength == 20);

    public static bool HasIchipCollection(IReadOnlyList<HidInterfaceDescriptor> interfaces) =>
        interfaces.Any(c =>
            c.InterfaceNumber is null or 1 &&
            c.UsagePage == 0xFF00 &&
            c.Usage == 0x0001 &&
            c.InputReportLength == 64 &&
            c.OutputReportLength == 64 &&
            c.FeatureReportLength == 0);

    public static bool HasAnyWirelessKeyboardVendorCollection(IReadOnlyList<HidInterfaceDescriptor> interfaces) =>
        HasSemicoCollection(interfaces) ||
        HasEvisionCollection(interfaces) ||
        HasSonixFefcCollection(interfaces) ||
        HasRongyuanControlCollection(interfaces) ||
        HasBy20ByteCollection(interfaces) ||
        interfaces.Any(c => c.UsagePage == 0xFF60 && c.Usage == 0x0061 && c.InputReportLength is 33 or 65 && c.OutputReportLength is 33 or 65);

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
    /// Parses the 20-byte Report ID 0x13 / Command 0x4A (or 0xCA masked) battery reply:
    /// [0]=0x13, ([1]&amp;0x7F)=0x4A, [5]=battery percent (1..100), [6]=power state (0x10 or 0x02 = charging, 0x01/0x00 = discharging).
    /// Rejects echoed request frames where payload bytes [4..18] are all zero.
    /// </summary>
    public static ParsedBattery ParseCompxKeyboardBatteryResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 7 || resp[0] != 0x13 || (resp[1] & 0x7F) != 0x4A)
            return default;

        // Ignore echo of an unanswered request (bytes [4..end-1] all zero)
        bool anyPayload = false;
        int checkEnd = Math.Min(resp.Length, 19);
        for (int i = 4; i < checkEnd; i++)
        {
            if (resp[i] != 0)
            {
                anyPayload = true;
                break;
            }
        }
        if (!anyPayload)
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

    // === SONiX 2.4 GHz KEYBOARD PROTOCOLS ===
    // Covers AJAZZ AK820 Pro (0C45:FDFD/FEFE), AK820 MAX (05AC:024F, 0C45:FEFD/FEFC), AK820 Max Plus (0C45:FEFE),
    // AK980 V2 (0C45:FEFE), AULA F108 Pro / F87 Pro V2C / F99 MAX, Epomaker, Weikav, NuPhy, Royal Kludge SONiX dongles.

    /// <summary>
    /// Builds the 33-byte (or 65-byte zero-padded for 0C45:FEF9/FEFA) SONiX 20 01 battery query:
    /// [0]=0x00 (Report ID), [1]=0x20, [2]=0x01, ..., [32]=0x21 (mod-256 sum of bytes 1..31).
    /// </summary>
    public static byte[] BuildSonixBatteryRequest(int reportLength = 33)
    {
        int len = Math.Max(reportLength, 33);
        var buf = new byte[len];
        buf[0] = 0x00;
        buf[1] = 0x20;
        buf[2] = 0x01;
        buf[32] = 0x21;
        return buf;
    }

    /// <summary>
    /// Parses a SONiX 20 01 battery reply (handles both Windows Report-ID-0-prefixed 33/65-byte and unprefixed 32/64-byte buffers).
    /// Returns <c>IsAsleep = true</c> when the dongle answers <c>20 01 00 00</c> (keyboard off/asleep or AK820 Max Plus needing GET_DEVICE_INFO).
    /// </summary>
    public static (ParsedBattery Battery, bool IsZeroOrAsleep) ParseSonixBatteryResponse(ReadOnlySpan<byte> resp)
    {
        ReadOnlySpan<byte> p = resp.Length >= 33 && resp[0] == 0x00 ? resp[1..] : resp;
        if (p.Length < 4 || p[0] != 0x20 || p[1] != 0x01 || p[2] != 0x00)
            return (default, false);

        byte level = p[3];
        if (level == 0)
            return (default, true);
        if (level > 100)
            return (default, false);

        // Optional Lofree LF2-v1 r3 extended charging telemetry ('L','F','2', 0x01, 'P', 0x01, power)
        BatteryStatus status = BatteryStatus.Discharging;
        if (p.Length >= 32 && p[5] == (byte)'L' && p[6] == (byte)'F' && p[7] == (byte)'2' && p[8] == 0x01 && p[9] == 0x50 && p[10] == 0x01)
        {
            status = p[11] switch
            {
                0x64 => level >= 100 ? BatteryStatus.Full : BatteryStatus.Charging,
                0x66 => BatteryStatus.Full,
                _ => BatteryStatus.Discharging
            };
        }

        return (new ParsedBattery(level, status, true), false);
    }

    /// <summary>
    /// Builds the AJAZZ web-driver / SONiX GET_DEVICE_INFO (command 0xAA 0x10) request.
    /// Supports:
    /// - 33-byte endpoints: <c>lengthByte = 24 (0x18)</c> (single-shot <c>lastPacket=true</c> or multi-frame 0/24/48)
    /// - 65-byte endpoints: <c>lengthByte = 48 (0x30)</c> or <c>56 (0x38)</c> single-shot (<c>lastPacket=true</c>)
    /// - 0C45:FEFC short mode (<c>00 AA 10 00 ...</c>)
    /// </summary>
    public static byte[] BuildSonixDeviceInfoRequest(
        int reportLength = 33,
        int address = 0,
        bool lastPacket = false,
        bool fefcShort = false,
        byte? lengthByte = null)
    {
        int len = Math.Max(reportLength, 33);
        var buf = new byte[len];
        buf[0] = 0x00;
        buf[1] = 0xAA;
        buf[2] = 0x10;
        if (!fefcShort)
        {
            buf[3] = lengthByte ?? (len >= 65 ? (byte)0x30 : (byte)24);
            buf[4] = (byte)(address & 0xFF);
            buf[5] = (byte)((address >> 8) & 0xFF);
            buf[7] = lastPacket ? (byte)1 : (byte)0;
        }
        return buf;
    }

    /// <summary>
    /// Builds a read-only SONiX web-driver session control frame (<c>0x01 COMMUNICATION_START</c> / <c>0x02 COMMUNICATION_END</c>).
    /// </summary>
    public static byte[] BuildSonixSessionCommandRequest(byte cmd, int reportLength = 65)
    {
        int len = Math.Max(reportLength, 33);
        var buf = new byte[len];
        buf[0] = 0x00;
        buf[1] = 0xAA;
        buf[2] = cmd;
        buf[7] = 0x01;
        return buf;
    }

    /// <summary>
    /// Builds the 65-byte legacy AK820 Pro Feature Report battery query on UsagePage <c>0xFF13</c> (<c>00 20 01 ...</c>).
    /// </summary>
    public static byte[] BuildSonixLegacyFeatureBatteryRequest(int featureLength = 65)
    {
        int len = Math.Max(featureLength, 65);
        var buf = new byte[len];
        buf[0] = 0x00;
        buf[1] = 0x20;
        buf[2] = 0x01;
        return buf;
    }

    /// <summary>
    /// Parses the 65-byte legacy AK820 Pro <c>0xFF13</c> Feature Report battery reply:
    /// <c>[0]=0x00, [1]=0x20, [2]=0x01, [4]=level (1..100, or 0xFF = wired full 100%)</c>.
    /// </summary>
    public static ParsedBattery ParseSonixLegacyFeatureBatteryResponse(ReadOnlySpan<byte> resp)
    {
        ReadOnlySpan<byte> p = resp.Length >= 65 && resp[0] == 0x00 ? resp[1..] : resp;
        if (p.Length < 4 || p[0] != 0x20 || p[1] != 0x01)
            return default;

        byte raw = p[3];
        if (raw == 0xFF)
            return new ParsedBattery(100, BatteryStatus.Full, true);
        if (raw is >= 1 and <= 100)
            return new ParsedBattery(raw, BatteryStatus.Discharging, true);

        return default;
    }

    /// <summary>
    /// Parses a SONiX / AJAZZ GET_DEVICE_INFO reply (<c>55 10 [lenOrType] 00 00 ... [24]=workMode, [25]=level, [26]=charging</c>)
    /// across both 33-byte (24-byte chunk) and 65-byte (48/56-byte chunk) responses, or 0C45:FEFC (<c>55 10 ... [25]=level</c>).
    /// </summary>
    public static ParsedBattery ParseSonixDeviceInfoResponse(ReadOnlySpan<byte> resp, bool fefcMode = false)
    {
        ReadOnlySpan<byte> p = (resp.Length == 33 || resp.Length == 65 || (resp.Length >= 33 && resp[0] == 0x00))
            && resp[0] == 0x00
            ? resp[1..]
            : resp;

        if (p.Length < 27 || p[0] != 0x55 || p[1] != 0x10)
            return default;

        if (fefcMode)
        {
            byte fefcLevel = p[25];
            return fefcLevel is >= 1 and <= 100
                ? new ParsedBattery(fefcLevel, BatteryStatus.Discharging, true)
                : default;
        }

        // Address 0 reply: p[3]=0, p[4]=0 (p[2] may be 0x18=24, 0x30=48, 0x38=56, or firmware type code!)
        if (p.Length < 32 || p[3] != 0 || p[4] != 0)
            return default;

        byte workMode = p[24]; // info[16]: 0=USB, 1=BT, 2=2.4G, 3=other
        byte level = p[25];    // info[17]: 1..100 %
        byte charge = p[26];   // info[18]: 0 = battery, 1 = charging

        if (workMode > 3 || level == 0 || level > 100)
            return default;

        var status = charge == 1
            ? (level >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(level, status, true);
    }

    public static bool IsSonixDeviceInfoAckPacket(ReadOnlySpan<byte> resp, int expectedAddress)
    {
        ReadOnlySpan<byte> p = (resp.Length >= 33 && resp[0] == 0x00) ? resp[1..] : resp;
        return p.Length >= 32 &&
               p[0] == 0x55 &&
               p[1] == 0x10 &&
               p[3] == (byte)(expectedAddress & 0xFF) &&
               p[4] == (byte)((expectedAddress >> 8) & 0xFF);
    }

    // === SEMICO TRI-MODE KEYBOARD PROTOCOL (VID 0x1A2C: 8FFF dongle, A036 AJAZZ AK820 Max Plus, A034 Attack Shark X98) ===

    public static byte[] BuildSemicoBatteryRequest(int reportLength = 65)
    {
        int len = Math.Max(reportLength, 65);
        var buf = new byte[len];
        buf[0] = 0x00;
        buf[1] = 0xAA;
        buf[2] = 0x55;
        buf[3] = 0xCC;
        buf[4] = 0x33;
        buf[5] = 0x0E;
        return buf;
    }

    /// <summary>
    /// Parses Semico <c>AA 55 CC 33 0E LL SS</c> reply (Report-ID-0-prefixed or unprefixed).
    /// <c>SS == 0</c> = keyboard offline/asleep; <c>SS in 1..3</c> = online with level <c>LL in 1..100</c>.
    /// </summary>
    public static (ParsedBattery Battery, bool IsOffline) ParseSemicoBatteryResponse(ReadOnlySpan<byte> resp)
    {
        ReadOnlySpan<byte> p = resp.Length >= 8 && resp[0] == 0x00 ? resp[1..] : resp;
        if (p.Length < 7 || p[0] != 0xAA || p[1] != 0x55 || p[2] != 0xCC || p[3] != 0x33 || p[4] != 0x0E)
            return (default, false);

        byte pct = p[5];
        byte state = p[6];

        if (state == 0)
            return (default, true);

        if (state > 3 || pct == 0 || pct > 100)
            return (default, false);

        return (new ParsedBattery(pct, BatteryStatus.Discharging, true), false);
    }

    // === EVISION / TELINK KEYBOARD & MOUSE PROTOCOL (VID 0x320F: 50C3 AJAZZ AK992, 5088/5055 EVision, 2275 AJ199 Pro) ===

    public static byte[] BuildEvisionBatteryRequest(ushort sequence, int reportLength = 64, byte flag = 0x00)
    {
        int len = Math.Max(reportLength, 32);
        var buf = new byte[len];
        buf[0] = 0x04;
        buf[1] = (byte)(sequence & 0xFF);
        buf[2] = (byte)(sequence >> 8);
        buf[3] = 0x1A;
        buf[4] = flag;
        return buf;
    }

    /// <summary>
    /// Parses an EVision / Telink Report ID 0x04 / Command 0x1A battery reply:
    /// <c>[0]=0x04, [1]=seqLo, [2]=seqHi, [3]=0x1A, [5]=0x00, [6]=0x00, [8]=percent (1..100), [9]=state (0=battery, 1/2=charging)</c>.
    /// </summary>
    public static (ParsedBattery Battery, bool IsAsleep) ParseEvisionBatteryResponse(ReadOnlySpan<byte> resp, ushort expectedSequence)
    {
        byte seqLo = (byte)(expectedSequence & 0xFF);
        byte seqHi = (byte)(expectedSequence >> 8);

        if (resp.Length >= 4 && resp[0] == 0x04 && resp[1] == seqLo && resp[2] == seqHi && resp[3] == 0xFF)
            return (default, true);

        if (resp.Length < 10 || resp[0] != 0x04 || resp[1] != seqLo || resp[2] != seqHi || resp[3] != 0x1A || resp[5] != 0x00 || resp[6] != 0x00)
            return (default, false);

        byte pct = resp[8];
        byte state = resp[9];
        if (pct == 0 || pct > 100 || state > 2)
            return (default, false);

        var status = state is 1 or 2
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return (new ParsedBattery(pct, status, true), false);
    }

    // === RONGYUAN (RY) DUAL-SLOT 2.4 GHz RECEIVER PROTOCOL (VID 0x3151 + RY Table — AJAZZ keyboards & AJ159/AJ179 mice) ===

    public readonly record struct RongyuanSlotStatus(
        ParsedBattery KeyboardBattery,
        bool KeyboardOnline,
        ParsedBattery MouseBattery,
        bool MouseOnline,
        bool IsValid);

    public static byte[] BuildRongyuanStatusRequest(int featureLength = 65)
    {
        int len = Math.Max(featureLength, 8);
        var buf = new byte[len];
        buf[0] = 0x00;
        buf[1] = 0xF7;
        return buf;
    }

    /// <summary>
    /// Parses a Rongyuan Feature Report 0x00 (or Report 0x05 on AJ159 PRO 3151:402D) dual-slot status frame:
    /// <c>[0]=0x00/0x05, [2]=keyboard %, [3]=mouse %, [4]=keyboard offline (0=online), [5]=mouse offline (0=online)</c>.
    /// </summary>
    public static RongyuanSlotStatus ParseRongyuanStatusResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 7)
            return default;

        if (resp[0] == 0x00)
        {
            if ((resp[2] | resp[3] | resp[4] | resp[5] | resp[6]) == 0)
                return default;

            bool kbOnline = resp[4] == 0;
            bool msOnline = resp[5] == 0;

            ParsedBattery kb = kbOnline && resp[2] is >= 1 and <= 100
                ? new ParsedBattery(resp[2], BatteryStatus.Discharging, true)
                : default;

            ParsedBattery ms = msOnline && resp[3] is >= 1 and <= 100
                ? new ParsedBattery(resp[3], BatteryStatus.Discharging, true)
                : default;

            return new RongyuanSlotStatus(kb, kbOnline, ms, msOnline, true);
        }

        if (resp[0] == 0x05 && resp[1] == 0x00)
        {
            bool kbOnline = resp.Length >= 8 && resp[4] == 0 && resp[2] is >= 1 and <= 100;
            ParsedBattery kb = kbOnline
                ? new ParsedBattery(resp[2], BatteryStatus.Discharging, true)
                : default;

            bool allowMouseWithKb = resp.Length >= 8 && resp[7] == 3 && kbOnline;
            bool msValid = (resp[2] == 0 || allowMouseWithKb) && resp[3] is >= 1 and <= 100;
            ParsedBattery ms = msValid
                ? new ParsedBattery(resp[3], BatteryStatus.Discharging, true)
                : default;

            if (kb.IsValid || ms.IsValid)
                return new RongyuanSlotStatus(kb, kbOnline, ms, msValid, true);
        }

        return default;
    }

    // === VIA CUSTOM VALUE 7 BATTERY PROTOCOL (FF60:0061) & I-CHIP (056D:C077) ===

    public static byte[] BuildViaCustomBatteryRequest(int reportLength = 33)
    {
        int len = Math.Max(reportLength, 32);
        var buf = new byte[len];
        if (len >= 33)
        {
            buf[0] = 0x00;
            buf[1] = 0x08; // id_custom_get_value
            buf[2] = 0x00; // channel 0
            buf[3] = 0x07; // value 7 (battery level)
        }
        else
        {
            buf[0] = 0x08;
            buf[1] = 0x00;
            buf[2] = 0x07;
        }
        return buf;
    }

    public static ParsedBattery ParseViaCustomBatteryResponse(ReadOnlySpan<byte> resp)
    {
        ReadOnlySpan<byte> p = resp.Length >= 33 && resp[0] == 0x00 ? resp[1..] : resp;
        if (p.Length < 4 || p[0] != 0x08 || p[1] != 0x00 || p[2] != 0x07)
            return default;

        byte pct = p[3];
        return pct is >= 1 and <= 100
            ? new ParsedBattery(pct, BatteryStatus.Discharging, true)
            : default;
    }

    public static byte[] BuildIchipBatteryRequest(int reportLength = 64)
    {
        int len = Math.Max(reportLength, 64);
        var buf = new byte[len];
        buf[0] = 0x0A;
        buf[1] = 0x05;
        return buf;
    }

    public static ParsedBattery ParseIchipBatteryResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 16 || resp[0] != 0x0A || resp[1] != 0x05)
            return default;

        byte pct = resp[14];
        return pct is >= 1 and <= 100
            ? new ParsedBattery(pct, BatteryStatus.Discharging, true)
            : default;
    }

    // === AKKO / ODM 25A7:2420 KEYBOARD FEATURE PROTOCOLS (0x83 & 0xFD/0xFB) ===

    public static byte[] BuildAkko2420StatusRequest(int featureLength = 65)
    {
        int len = Math.Max(featureLength, 65);
        var buf = new byte[len];
        buf[0] = 0x00;
        buf[1] = 0x83;
        buf[8] = unchecked((byte)~0x83); // 0x7C
        return buf;
    }

    public static ParsedBattery ParseAkko2420StatusResponse(ReadOnlySpan<byte> resp)
    {
        ReadOnlySpan<byte> p = resp.Length >= 65 && resp[0] == 0x00 ? resp[1..] : resp;
        if (p.Length < 6 || p[1] == 0 || p[1] > 100)
            return default;

        if (p[3] == 0x01 && p[4] == 0x00 && p[5] == 0x01)
        {
            bool charging = p[2] != 0;
            var st = charging
                ? (p[1] >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
                : BatteryStatus.Discharging;
            return new ParsedBattery(p[1], st, true);
        }

        return default;
    }

    public static ParsedBattery ParseAkko2420FbBatteryResponse(ReadOnlySpan<byte> resp)
    {
        ReadOnlySpan<byte> p = resp.Length >= 65 && resp[0] == 0x00 ? resp[1..] : resp;
        if (p.Length < 4 || p[0] > 1 || p[2] > 1 || p[3] > 1 || p[1] == 0 || p[1] > 100)
            return default;

        return new ParsedBattery(p[1], BatteryStatus.Discharging, true);
    }

    // === AJAZZ WIRELESS MICE (AJ179 V2 MAX 249A:5C2F & AJ200/AJ200P 363C:*) ===

    public static byte[] BuildAjazzAj179Request(int reportLength = 33)
    {
        int len = Math.Max(reportLength, 33);
        var buf = new byte[len];
        buf[0] = 0x00;
        buf[1] = 0x10;
        return buf;
    }

    public static ParsedBattery ParseAjazzAj179Response(ReadOnlySpan<byte> resp)
    {
        ReadOnlySpan<byte> p = resp.Length >= 33 && resp[0] == 0x00 ? resp[1..] : resp;
        if (p.Length < 32)
            return default;

        // Announcement frame: [0]=0xC0, [1]=0x01, [2]=level (1..100)
        if (p[0] == 0xC0)
            return p[1] == 0x01 && p[2] is >= 1 and <= 100
                ? new ParsedBattery(p[2], BatteryStatus.Discharging, true)
                : default;

        // Info frame: [0]=0x10, [1]=0x00, [2]=0x01, [3]=0x0B, [31]=sum(4..30), [13]=level, [14]==0 charging
        if (p[0] != 0x10 || p[1] != 0x00 || p[2] != 0x01 || p[3] != 0x0B)
            return default;

        int sum = 0;
        for (int i = 4; i < 31; i++)
            sum += p[i];

        if ((sum & 0xFF) != p[31] || p[13] == 0 || p[13] > 100)
            return default;

        bool charging = p[14] == 0;
        var st = charging
            ? (p[13] >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;
        return new ParsedBattery(p[13], st, true);
    }

    public static byte[] BuildAjazzAj200pRequest(int reportLength = 128)
    {
        int len = Math.Max(reportLength, 128);
        var buf = new byte[len];
        buf[0] = 0x0B;
        buf[1] = 0x13;
        buf[2] = 0x00;
        return buf;
    }

    public static ParsedBattery ParseAjazzAj200pResponse(ReadOnlySpan<byte> resp)
    {
        if (resp.Length < 21 || resp[0] is not (0x0A or 0x0B) || resp[1] != 0x13 || resp[2] < 18 || resp[3] != 0x00)
            return default;

        byte pct = resp[18];
        if (pct == 0 || pct > 100)
            return default;

        bool charging = resp[20] != 1 && resp[17] == 1;
        var st = charging
            ? (pct >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;
        return new ParsedBattery(pct, st, true);
    }

    // === KNOWN WIRELESS BRAND PID TABLES ===

    public static bool IsKnownSonixKeyboardPid(ushort vid, ushort pid) =>
        (vid == SonixVid && pid is 0xFDFD or 0xFEFE or 0xFEFD or 0xFEFC or 0xFEF9 or 0xFEFA or 0x8009 or 0x800A or 0x8039) ||
        (vid == 0x342D && pid is 0xE479 or 0xE411 or 0xE489 or 0xE485 or 0xE4BC or 0xE4C2 or 0xE407 or 0xE51A or 0xE487 or 0xE537 or 0xE49F or 0xE4C5 or 0xE471 or 0xEA80 or 0xE40B or 0xE406 or 0xE421 or 0xE453 or 0xE494 or 0xE4D2 or 0xE4D3 or 0xE4E3 or 0xE50A or 0xE538 or 0xE543 or 0xE554) ||
        (vid == 0x36B0 && pid is 0x3002 or 0x30BD or 0x3122 or 0x3035 or 0x3005 or 0x2003 or 0x300E or 0x30A9 or 0x30C3 or 0x30CC or 0x30DB) ||
        (vid == 0x362D && pid is 0xD028 or 0xD030 or 0xD101 or 0xD107 or 0x1310 or 0x1313 or 0x1316 or 0x1329 or 0x132B or 0x150C) ||
        (vid == 0x19F5 && pid is 0x3245 or 0x3265 or 0x32F5) ||
        (vid == 0x388D && pid is 0x0002 or 0x0003) ||
        (vid == 0x0DB0 && pid is 0x0CA0 or 0x8A8F) ||
        (vid == 0x373B && pid is 0x111F or 0x1053 or 0x1151 or 0x1193 or 0x11FF) ||
        (vid == 0x55D4 && pid == 0x0664) ||
        (vid == 0xFFFE && pid is 0x003D or 0x0047) ||
        (vid == 0x6D66 && pid is 0x8888 or 0x8572) ||
        (vid == 0x1EA7 && pid == 0xCED3) ||
        (vid == 0x222C && pid == 0x111C) ||
        (vid == 0x28E9 && pid is 0x3199 or 0xCB0C or 0xCB66) ||
        (vid == 0x3869 && pid is 0x63E1 or 0x7C18) ||
        (vid == 0x379A && pid == 0x0303) ||
        (vid == 0x514B && pid == 0x4D02) ||
        (vid == 0xA1C3 && pid == 0xB0BB);

    public static bool IsSemicoKeyboardPid(ushort vid, ushort pid) =>
        vid == SemicoVid && pid is 0x8FFF or 0xA036 or 0xA034;

    public static bool IsEvisionKeyboardPid(ushort vid, ushort pid) =>
        (vid == EvisionVid && pid is 0x50C3 or 0x5088) ||
        (vid == 0x3738 && pid == 0x00BB) ||
        (vid == 0x373B && pid is 0x1012 or 0x305F);

    public static bool IsEvisionMousePid(ushort vid, ushort pid) =>
        vid == EvisionVid && pid is 0x2275 or 0x226F;

    public static bool IsKnownEvisionCableProduct(string? productName)
    {
        if (string.IsNullOrWhiteSpace(productName))
            return false;

        var n = productName.ToLowerInvariant();
        return n.Contains("ajazz", StringComparison.Ordinal) ||
               n.Contains("ak992", StringComparison.Ordinal) ||
               n.Contains("ak966", StringComparison.Ordinal) ||
               n.Contains("atk v75x", StringComparison.Ordinal) ||
               n.Contains("vgn", StringComparison.Ordinal) ||
               n.Contains("vxe", StringComparison.Ordinal) ||
               n.Contains("rainy 75", StringComparison.Ordinal) ||
               n.Contains("wireless", StringComparison.Ordinal);
    }

    public static bool IsKnownByKeyboardReceiverPid(ushort vid, ushort pid) =>
        (vid == SinoWealthVid && pid is 0x01BB or 0x0150 or 0x0148 or 0x0233 or 0x01E4) ||
        (vid == 0x379A && pid is 0xA009 or 0xA006);

    public static bool IsIchipKeyboardPid(ushort vid, ushort pid) =>
        vid == IchipVid && pid == 0xC077;

    public static bool IsAjazzMousePid(ushort vid, ushort pid) =>
        (vid == AjazzAj179DongleVid && pid == 0x5C2F) ||
        (vid == AjazzAj179CableVid && pid is 0x5D2E or 0x5C2E or 0x5E2E) ||
        (vid == EvisionVid && pid == 0x2275) ||
        (vid == AjazzAj200pVid && pid is 0xED00 or 0xED05 or 0xED08 or 0xED0A or 0xED0C or 0xED1C or 0xED1E or 0xED26 or 0xFC08 or 0xFC0A or 0xFC0C or 0xFC1C or 0xFC1E or 0xFC26);

    private static readonly HashSet<uint> KnownRongyuanReceivers =
    [
        0x046A012F, 0x0DB0197E, 0x0DB08E9A, 0x145F0376, 0x145F038D, 0x14A5C045,
        0x25AA2008, 0x25AA4008, 0x25AA4018,
        0x31514011, 0x31514014, 0x31514017, 0x31514021, 0x31514027, 0x3151402D, 0x31514038,
        0x31515006, 0x31515007, 0x31515008, 0x31515020, 0x31515026, 0x3151502B, 0x31515031,
        0x31515037, 0x31515038, 0x3151503D, 0x3151503F, 0x31515040, 0x31515042, 0x31515045,
        0x3151504B, 0x3151504E, 0x31515050, 0x31515052, 0x31515055, 0x3151505A,
        0x342DE3E0, 0x342DE3E1, 0x342DE3E2, 0x342DE3E6, 0x342DE3E7, 0x342DE3E8,
        0x342DE3F5, 0x342DE3F6, 0x342DE3F7, 0x342DE3FB, 0x342DE3FC, 0x342DE3FD,
        0x347AA302, 0x347AA305,
        0x374AA205, 0x374AA217, 0x374AA220, 0x374AA223, 0x374AA226, 0x374AA229,
        0x374AA234, 0x374AA237, 0x374AA251, 0x374AA263, 0x374AA268, 0x374AA272,
        0x374AA281, 0x374AA311, 0x374AA314, 0x374AA319, 0x374AA322, 0x374AA329,
        0x374AA334, 0x374AA340, 0x374AA355,
        0x379A1804, 0x379A1806, 0x379A1807,
        0x38A90002,
        0x38EE0000, 0x38EE0002, 0x38EE0004, 0x38EE0039,
        0x391D1A04, 0x391D1A08, 0x391D1A0E, 0x391D1A13, 0x391D1A25, 0x391D1A2B, 0x391D1A34, 0x391D2017, 0x391D2A05,
        0x39AB7000, 0x39AB7003, 0x39AB7006, 0x39AB7007, 0x39AB7008, 0x39AB7009,
    ];

    private static readonly HashSet<uint> KnownRongyuanWiredMice =
    [
        0x25AA4005, 0x25AA4006, 0x25AA4007, 0x25AA4019,
        0x3151400B, 0x31514026, 0x3151402A, 0x31515032, 0x31515035, 0x3151503A, 0x31515043, 0x31515058,
        0x347AA301, 0x347AA304,
        0x374AA310, 0x374AA313, 0x374AA318, 0x374AA321, 0x374AA328, 0x374AA354,
        0x379A3357, 0x38A90019, 0x38A90021, 0x38EE0038,
        0x391D1004, 0x391D1008, 0x391D100F, 0x391D1015, 0x391D1028, 0x391D102F, 0x391D103A,
        0x39AB6001, 0x39AB6003, 0x39AB6007, 0x39AB6009,
    ];

    public static bool IsKnownRongyuanReceiverPid(ushort vid, ushort pid) =>
        KnownRongyuanReceivers.Contains(((uint)vid << 16) | pid);

    public static bool IsKnownRongyuanWiredMousePid(ushort vid, ushort pid) =>
        KnownRongyuanWiredMice.Contains(((uint)vid << 16) | pid);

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

        if (vid == SonixVid)
        {
            return pid switch
            {
                0xFDFD or 0x8009 or 0x800A => "AJAZZ AK820 Pro",
                0x8039 => "AJAZZ AK980 PRO",
                0xFEFD => "AJAZZ AK820 MAX",
                0xFEFE or 0xFEFA => "AJAZZ Wireless Keyboard",
                0xFEFC => "AJAZZ / AULA Wireless Keyboard",
                _ => null
            };
        }

        if (vid == SemicoVid)
        {
            return pid switch
            {
                0xA036 => "AJAZZ AK820 Max Plus",
                0xA034 => "Attack Shark X98",
                _ => null
            };
        }

        if (vid == EvisionVid)
        {
            return pid switch
            {
                0x50C3 => "AJAZZ AK992",
                0x2275 => "AJAZZ AJ199 PRO",
                0x226F => "Redragon Wireless Mouse",
                _ => null
            };
        }

        if (vid == AjazzAj179DongleVid && pid == 0x5C2F)
            return "AJAZZ AJ179 V2 MAX";

        if (vid == AjazzAj179CableVid && pid is 0x5D2E or 0x5C2E or 0x5E2E)
            return "AJAZZ AJ179";

        if (vid == AjazzAj200pVid && IsAjazzMousePid(vid, pid))
            return "AJAZZ AJ200";

        if (vid == RongyuanAjazzVid)
        {
            return pid switch
            {
                0x402D => "AJAZZ AJ159 / AJ179 PRO",
                0x5007 => "AJAZZ AJ159 APEX",
                0x5038 => "MonsGeek Wireless Keyboard",
                _ => null
            };
        }

        return null;
    }
}
