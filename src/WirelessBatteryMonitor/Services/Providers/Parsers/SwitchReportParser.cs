using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Providers.Parsers;

/// <summary>
/// Pure report parser for Nintendo Switch Pro Controller and Joy-Con HID input reports (0x21, 0x30, 0x31).
/// </summary>
public static class SwitchReportParser
{
    public const ushort NintendoVendorId = 0x057E;
    public const ushort JoyConLeftPid = 0x2006;
    public const ushort JoyConRightPid = 0x2007;
    public const ushort SwitchProPid = 0x2009;

    public static bool IsSwitchController(ushort vid, ushort pid) =>
        vid == NintendoVendorId && (pid == SwitchProPid || pid == JoyConLeftPid || pid == JoyConRightPid);

    public static string GetControllerName(ushort pid) => pid switch
    {
        SwitchProPid => "Nintendo Switch Pro Controller",
        JoyConLeftPid => "Nintendo Joy-Con (L)",
        JoyConRightPid => "Nintendo Joy-Con (R)",
        _ => "Nintendo Controller"
    };

    public static ParsedBattery ParseReport(ReadOnlySpan<byte> report)
    {
        if (report.Length < 3)
            return default;

        byte reportId = report[0];
        if (reportId is not (0x21 or 0x30 or 0x31))
            return default;

        int highNibble = (report[2] >> 4) & 0x0F;
        bool isCharging = (highNibble & 0x01) != 0;
        int levelBits = (highNibble >> 1) & 0x07;

        int? percent = levelBits switch
        {
            >= 4 => 100,
            3 => 75,
            2 => 50,
            1 => 25,
            0 => 5,
            _ => null
        };

        if (percent is null)
            return default;

        BatteryStatus status = isCharging
            ? (percent >= 100 ? BatteryStatus.Full : BatteryStatus.Charging)
            : BatteryStatus.Discharging;

        return new ParsedBattery(percent, status, true);
    }
}
