using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Services.Providers.Parsers;

/// <summary>
/// Pure hardware-accurate battery parser &amp; multi-source reconciler for Microsoft Xbox Wireless Controllers
/// (Xbox One S, Xbox Series X|S, Xbox Elite Series 2, Xbox Adaptive, Xbox 360 Wireless).
///
/// Fixes the notorious Windows 10/11 "always stuck at 100% until dead" bug caused by:
/// 1) Generic HID scaling clamping Xbox Bluetooth HID Report 0x04 packed bitfields (e.g. 0x84 = 132 = EMPTY!) to 100%,
/// 2) Windows.Gaming.Input / Windows PnP caching a frozen 100% handshake value while XInput or BLE GATT reports Low/Medium/Empty.
/// </summary>
public static class XboxBatteryParser
{
    public const ushort MicrosoftVendorId = 0x045E;

    public static bool IsXboxController(ushort vendorId, ushort productId)
    {
        if (vendorId != MicrosoftVendorId)
            return false;

        return productId is
            0x02D1 or // Xbox One Controller (USB)
            0x02DD or // Xbox One Controller (Firmware 2015)
            0x02E0 or // Xbox One S Controller (Bluetooth Classic)
            0x02E3 or // Xbox One Elite Controller
            0x02EA or // Xbox One S Controller (USB / Adapter)
            0x02FD or // Xbox One S Controller (Bluetooth updated firmware)
            0x02FE or // Xbox Wireless Adapter for Windows
            0x02FF or // Xbox Wireless Adapter (alt)
            0x0B00 or // Xbox Elite Wireless Controller Series 2 (USB / Adapter)
            0x0B05 or // Xbox Elite Wireless Controller Series 2 (Bluetooth Classic)
            0x0B0A or // Xbox Adaptive Controller (USB)
            0x0B0C or // Xbox Adaptive Controller (Bluetooth Classic)
            0x0B12 or // Xbox Series X|S Controller (USB / Adapter)
            0x0B13 or // Xbox Series X|S Controller (Bluetooth LE)
            0x0B20 or // Xbox Series X|S Controller (BLE alt)
            0x0B21 or // Xbox Adaptive Controller (BLE)
            0x0B22;   // Xbox Elite Wireless Controller Series 2 (BLE)
    }

    public static bool IsXboxName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        name.Contains("xbox", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Parses the raw battery byte from Xbox Bluetooth HID Report ID 0x04 (UsagePage 0x06, Usage 0x20).
    /// - When bit 7 (0x80 = online/present) is set: decodes the Microsoft packed bitfield (matches Linux xpadneo/hid-microsoft):
    ///     bits 0..1 (raw &amp; 0x03): capacity level (0=Empty 5%, 1=Low 25%, 2=Medium 65%, 3=Full 100%)
    ///     bits 2..3 (raw &amp; 0x0C): power source (0x00=USB wired, 0x04=Alkaline AA, 0x08=Rechargeable NiMH/Li-Ion, 0x0C=Error)
    ///     bit  4    (raw &amp; 0x10): actively charging
    /// - When bit 7 is 0 and logicalMax == 100 and raw is 1..100: accepts standard linear percentage from newer BLE HID descriptors.
    /// </summary>
    public static ParsedBattery ParseBluetoothHidBatteryByte(byte raw, int logicalMax = 255)
    {
        if (raw == 0x00)
            return default;

        // Packed Xbox HID Report 0x04 bitfield (0x80..0xFF: online bit set -> NEVER a linear 0..100%!)
        if ((raw & 0x80) != 0)
        {
            int mode = (raw & 0x0C) >> 2;
            bool charging = (raw & 0x10) != 0;
            int level = raw & 0x03;

            // Mode 0 (0x00) without charging = USB wired without battery pack
            if (mode == 0 && !charging)
                return new ParsedBattery(null, BatteryStatus.WiredNoBattery, IsValid: true);

            // Mode 3 (0x0C) = hardware fault / unreadable battery pack -> do not fabricate
            if (mode == 3)
                return default;

            int percent = level switch
            {
                0 => 5,
                1 => 25,
                2 => 65,
                _ => 100
            };

            BatteryStatus status = charging
                ? BatteryStatus.Charging
                : (level == 3 ? BatteryStatus.Full : BatteryStatus.Discharging);

            return new ParsedBattery(percent, status, IsValid: true);
        }

        // Standard linear percentage (only when HID descriptor explicitly declares 0..100 range)
        if (logicalMax == 100 && raw <= 100)
        {
            return new ParsedBattery(
                raw,
                raw >= 99 ? BatteryStatus.Full : BatteryStatus.Discharging,
                IsValid: true);
        }

        return default;
    }

    /// <summary>
    /// Decodes XInputGetBatteryInformation into percentage, status, and confidence.
    /// Non-Full drops (Medium/Low/Empty) receive higher confidence (78) than Full (40) because
    /// broken Windows Bluetooth stacks often default XInput to BATTERY_LEVEL_FULL (100%), whereas
    /// Medium/Low/Empty proves live hardware telemetry was actually received.
    /// </summary>
    public static (int? Percent, BatteryStatus Status, int Confidence)? ParseXInputBattery(byte batteryType, byte batteryLevel)
    {
        if (batteryType == XInputNative.BATTERY_TYPE_DISCONNECTED)
            return null;

        if (batteryType == XInputNative.BATTERY_TYPE_WIRED)
            return (null, BatteryStatus.WiredNoBattery, 15);

        if (batteryType == XInputNative.BATTERY_TYPE_UNKNOWN)
            return (null, BatteryStatus.Unknown, 0);

        return batteryLevel switch
        {
            XInputNative.BATTERY_LEVEL_EMPTY => (5, BatteryStatus.Discharging, 78),
            XInputNative.BATTERY_LEVEL_LOW => (25, BatteryStatus.Discharging, 78),
            XInputNative.BATTERY_LEVEL_MEDIUM => (65, BatteryStatus.Discharging, 78),
            XInputNative.BATTERY_LEVEL_FULL => (100, BatteryStatus.Discharging, 40),
            _ => (null, BatteryStatus.Unknown, 0)
        };
    }

    /// <summary>
    /// Reconciles Windows.Gaming.Input BatteryReport with XInput 1.4 battery info for the same controller slot.
    /// Prevents frozen Windows.Gaming.Input 100% readings (Remaining == FullCharge with 0/null charge rate)
    /// from masking real XInput Low/Medium/Empty drops or overriding live BLE GATT / HID 0x04 telemetry.
    /// </summary>
    public static (int? Percent, BatteryStatus Status, int Confidence, string SourceName) ReconcileWgiAndXInput(
        int? wgiPercent,
        BatteryStatus wgiStatus,
        int? wgiChargeRateMw,
        (int? Percent, BatteryStatus Status, int Confidence)? xinput)
    {
        if (wgiStatus == BatteryStatus.WiredNoBattery)
            return (null, BatteryStatus.WiredNoBattery, 15, "Windows.Gaming.Input");

        bool wgiLooksPotentiallyStaleFull =
            wgiPercent.HasValue &&
            wgiPercent.Value >= 95 &&
            wgiStatus != BatteryStatus.Charging &&
            (!wgiChargeRateMw.HasValue || wgiChargeRateMw.Value == 0);

        // If WGI claims ~100% (non-charging) while XInput reports a real lower discharge tier (Medium/Low/Empty),
        // trust XInput — WGI on Windows frequently gets stuck at Remaining == FullCharge!
        if (wgiLooksPotentiallyStaleFull &&
            xinput is { Percent: { } xPct } &&
            xPct <= 70 &&
            xinput.Value.Status != BatteryStatus.WiredNoBattery)
        {
            return (xPct, xinput.Value.Status, xinput.Value.Confidence, "XInput 1.4");
        }

        if (wgiPercent.HasValue)
        {
            // Granular non-100% or actively charging WGI readings get high confidence (88).
            // Potentially stale 100% idle readings get modest confidence (50) so live BLE GATT (100) / HID 0x04 (94)
            // / non-100% PnP (90) override them immediately, while truly full controllers still show 100%.
            int wgiConfidence = wgiLooksPotentiallyStaleFull ? 50 : 88;
            return (wgiPercent.Value, wgiStatus, wgiConfidence, "Windows.Gaming.Input");
        }

        if (xinput.HasValue)
            return (xinput.Value.Percent, xinput.Value.Status, xinput.Value.Confidence, "XInput 1.4");

        return (null, BatteryStatus.Unknown, 0, "XInput 1.4");
    }
}
