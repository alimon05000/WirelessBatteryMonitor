using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Providers.Parsers;

/// <summary>
/// Pure parsers for Logitech HID++ 2.0 battery features:
/// - Feature 0x1004 (Unified Battery)
/// - Feature 0x1000 (Battery Status)
/// - Feature 0x1001 (Battery Voltage)
/// - Feature 0x0005 (Device Type &amp; Name)
/// </summary>
public static class LogitechHidppParser
{
    public const ushort LogitechVendorId = 0x046D;

    public const ushort FeatureDeviceName = 0x0005;
    public const ushort FeatureBatteryStatus = 0x1000;
    public const ushort FeatureBatteryVoltage = 0x1001;
    public const ushort FeatureUnifiedBattery = 0x1004;

    // Standard Li-Ion/Li-Po discharge lookup table (mV -> %) from Linux hid-logitech-hidpp / Solaar
    private static readonly (int Millivolts, int Percent)[] VoltageCurve =
    [
        (4186, 100), (4156, 95), (4143, 90), (4133, 85), (4122, 80),
        (4113, 75),  (4103, 70), (4094, 65), (4086, 60), (4075, 55),
        (4067, 50),  (4059, 45), (4054, 40), (4047, 35), (4038, 30),
        (4026, 25),  (4011, 20), (3991, 15), (3963, 10), (3915, 5),
        (3780, 1),   (3500, 0)
    ];

    /// <summary>
    /// Parses HID++ 2.0 Feature 0x1004 (Unified Battery) get_status response parameters (bytes starting at report[4]).
    /// </summary>
    public static ParsedBattery ParseUnifiedBattery(ReadOnlySpan<byte> parameters)
    {
        if (parameters.Length < 3)
            return default;

        byte soc = parameters[0];
        byte levelMask = parameters[1];
        byte chargeStatus = parameters[2];

        int? percent = null;
        if (soc is >= 1 and <= 100)
        {
            percent = soc;
        }
        else if (levelMask != 0)
        {
            percent = (levelMask & 0x08) != 0 ? 90
                    : (levelMask & 0x04) != 0 ? 50
                    : (levelMask & 0x02) != 0 ? 20
                    : (levelMask & 0x01) != 0 ? 5
                    : null;
        }

        if (percent is null)
            return default;

        BatteryStatus status = chargeStatus switch
        {
            0 => BatteryStatus.Discharging,
            1 or 2 or 4 => BatteryStatus.Charging,
            3 => BatteryStatus.Full,
            _ => BatteryStatus.Unknown
        };

        if (status == BatteryStatus.Full && percent < 100 && soc == 0)
            percent = 100;

        return new ParsedBattery(percent, status, true);
    }

    /// <summary>
    /// Parses HID++ 2.0 Feature 0x1000 (Battery Status) get_battery_level_status response parameters.
    /// </summary>
    public static ParsedBattery ParseBatteryStatus(ReadOnlySpan<byte> parameters)
    {
        if (parameters.Length < 3)
            return default;

        byte level = parameters[0];
        byte statusByte = parameters[2];

        if (level > 100)
            return default;

        BatteryStatus status = statusByte switch
        {
            0 => BatteryStatus.Discharging,
            1 or 2 or 4 => BatteryStatus.Charging,
            3 => BatteryStatus.Full,
            _ => BatteryStatus.Unknown
        };

        return new ParsedBattery(level, status, true);
    }

    /// <summary>
    /// Parses HID++ 2.0 Feature 0x1001 (Battery Voltage) get_battery_voltage response parameters.
    /// </summary>
    public static ParsedBattery ParseBatteryVoltage(ReadOnlySpan<byte> parameters)
    {
        if (parameters.Length < 3)
            return default;

        int mv = (parameters[0] << 8) | parameters[1];
        byte flags = parameters[2];

        if (mv < 1000 || mv > 5500)
            return default;

        // Alkaline AA/AAA devices (e.g. G305 Lightspeed!) operate around 900mV..1600mV!
        int percent;
        if (mv <= 1800)
        {
            percent = MapAlkalineMillivolts(mv);
        }
        else
        {
            percent = MapLithiumMillivolts(mv);
        }

        bool externalPower = (flags & 0x80) != 0;
        bool charging = externalPower && ((flags & 0x30) != 0 || (flags & 0x07) is 1 or 2);
        bool full = externalPower && !charging && percent >= 98;

        BatteryStatus status = full ? BatteryStatus.Full
            : charging ? BatteryStatus.Charging
            : BatteryStatus.Discharging;

        return new ParsedBattery(percent, status, true);
    }

    public static int MapLithiumMillivolts(int mv)
    {
        if (mv >= VoltageCurve[0].Millivolts) return 100;
        if (mv <= VoltageCurve[^1].Millivolts) return 0;

        for (int i = 0; i < VoltageCurve.Length - 1; i++)
        {
            var (hiMv, hiPct) = VoltageCurve[i];
            var (loMv, loPct) = VoltageCurve[i + 1];
            if (mv <= hiMv && mv >= loMv)
            {
                double t = (double)(mv - loMv) / (hiMv - loMv);
                return (int)Math.Round(loPct + t * (hiPct - loPct));
            }
        }

        return 0;
    }

    public static int MapAlkalineMillivolts(int mv)
    {
        // Typical 1.5V AA cell curve (Logitech G305 / M-series wireless mice)
        if (mv >= 1500) return 100;
        if (mv >= 1400) return 85 + (mv - 1400) * 15 / 100;
        if (mv >= 1300) return 60 + (mv - 1300) * 25 / 100;
        if (mv >= 1200) return 30 + (mv - 1200) * 30 / 100;
        if (mv >= 1100) return 10 + (mv - 1100) * 20 / 100;
        if (mv >= 1000) return (mv - 1000) * 10 / 100;
        return 0;
    }

    public static DeviceType MapDeviceType(byte hidppType) => hidppType switch
    {
        0 or 2 => DeviceType.Keyboard,
        3 or 4 or 5 => DeviceType.Mouse,
        8 => DeviceType.Headphones,
        _ => DeviceType.Other
    };
}
