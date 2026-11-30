using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Providers.Parsers;

public readonly record struct ParsedBattery(int? Percent, BatteryStatus Status, bool IsValid);

/// <summary>
/// Pure binary report parsers for Sony DualShock 4 and DualSense controllers (USB and Bluetooth extended reports).
/// Matches the Linux kernel hid-playstation specification.
/// </summary>
public static class PlayStationReportParser
{
    public const ushort SonyVendorId = 0x054C;

    public const ushort DualShock4V1Pid = 0x05C4;
    public const ushort DualShock4V2Pid = 0x09CC;
    public const ushort DualShock4DonglePid = 0x0BA0;

    public const ushort DualSensePid = 0x0CE6;
    public const ushort DualSenseEdgePid = 0x0DF2;

    public static bool IsDualShock4(ushort vid, ushort pid) =>
        vid == SonyVendorId && (pid == DualShock4V1Pid || pid == DualShock4V2Pid || pid == DualShock4DonglePid);

    public static bool IsDualSense(ushort vid, ushort pid) =>
        vid == SonyVendorId && (pid == DualSensePid || pid == DualSenseEdgePid);

    public static string GetControllerName(ushort pid) => pid switch
    {
        DualShock4V1Pid => "DualShock 4",
        DualShock4V2Pid => "DualShock 4",
        DualShock4DonglePid => "DualShock 4 (Wireless Adapter)",
        DualSensePid => "DualSense",
        DualSenseEdgePid => "DualSense Edge",
        _ => "PlayStation Controller"
    };

    /// <summary>
    /// Parses a DualShock 4 HID input report (USB 0x01 [>=31 bytes] or Bluetooth extended 0x11 [>=33 bytes]).
    /// </summary>
    public static ParsedBattery ParseDualShock4(ReadOnlySpan<byte> report)
    {
        if (report.Length == 0)
            return default;

        int statusIndex;
        if (report[0] == 0x01 && report.Length >= 31)
        {
            statusIndex = 30;
        }
        else if (report[0] == 0x11 && report.Length >= 33)
        {
            statusIndex = 32;
        }
        else
        {
            return default;
        }

        byte status = report[statusIndex];
        bool cableConnected = (status & 0x10) != 0;
        int rawLevel = status & 0x0F;

        if (cableConnected)
        {
            if (rawLevel < 10)
            {
                int pct = Math.Min(rawLevel * 10 + 5, 100);
                return new ParsedBattery(pct, BatteryStatus.Charging, true);
            }

            if (rawLevel is 10 or 11)
            {
                return new ParsedBattery(100, BatteryStatus.Full, true);
            }

            return new ParsedBattery(null, BatteryStatus.Unknown, false);
        }
        else
        {
            if (rawLevel <= 10)
            {
                int pct = rawLevel == 10 ? 100 : Math.Min(rawLevel * 10 + 5, 100);
                return new ParsedBattery(pct, BatteryStatus.Discharging, true);
            }

            return new ParsedBattery(null, BatteryStatus.Unknown, false);
        }
    }

    /// <summary>
    /// Parses a DualSense / DualSense Edge HID input report (USB 0x01 [>=55 bytes] or Bluetooth extended 0x31 [>=56 bytes]).
    /// </summary>
    public static ParsedBattery ParseDualSense(ReadOnlySpan<byte> report)
    {
        if (report.Length == 0)
            return default;

        int statusIndex;
        if (report[0] == 0x01 && report.Length >= 55)
        {
            statusIndex = 53;
        }
        else if (report[0] == 0x31 && report.Length >= 56)
        {
            statusIndex = 54;
        }
        else
        {
            return default;
        }

        byte status0 = report[statusIndex];
        int rawLevel = status0 & 0x0F;
        int chargingState = (status0 >> 4) & 0x0F;

        int pct = Math.Min(rawLevel * 10 + 5, 100);

        return chargingState switch
        {
            0x0 => new ParsedBattery(pct, BatteryStatus.Discharging, true),
            0x1 => new ParsedBattery(pct, BatteryStatus.Charging, true),
            0x2 => new ParsedBattery(100, BatteryStatus.Full, true),
            0xA or 0xB or 0xF when rawLevel <= 10 => new ParsedBattery(pct, BatteryStatus.Unknown, true),
            _ => default
        };
    }
}
