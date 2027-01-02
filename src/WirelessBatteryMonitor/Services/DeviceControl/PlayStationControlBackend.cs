using WirelessBatteryMonitor.Localization;
using System.IO;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Providers.Parsers;

namespace WirelessBatteryMonitor.Services.DeviceControl;

/// <summary>
/// Pure, unit-testable Sony DualShock 4 &amp; DualSense HID output report builders (USB &amp; Bluetooth with exact BT CRC-32).
/// </summary>
public static class PlayStationOutputBuilder
{
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static byte[] BuildDualShock4UsbReport(byte r, byte g, byte b, byte smallRumble = 0, byte largeRumble = 0, bool ledOnly = false)
    {
        var report = new byte[32];
        report[0] = 0x05; // USB Output Report ID
        // Bit 0 (0x01) = rumble motors, Bit 1 (0x02) = LED RGB, Bit 2 (0x04) = LED flash.
        // Using 0x02 in ledOnly mode updates ONLY the lightbar color without cancelling ongoing game vibration!
        report[1] = ledOnly ? (byte)0x02 : (byte)0xFF;
        if (!ledOnly)
        {
            report[4] = smallRumble;
            report[5] = largeRumble;
        }
        report[6] = r;
        report[7] = g;
        report[8] = b;
        return report;
    }

    public static byte[] BuildDualShock4BluetoothReport(byte r, byte g, byte b, byte smallRumble = 0, byte largeRumble = 0, bool ledOnly = false)
    {
        var report = new byte[78];
        report[0] = 0x11; // BT Output Report ID
        report[1] = 0xC0; // HID + CRC
        report[2] = 0x20;
        // Bit 1 (0x02) = LED RGB only (never touches game rumble motors!)
        report[3] = ledOnly ? (byte)0x02 : (byte)0xF3;
        if (!ledOnly)
        {
            report[6] = smallRumble;
            report[7] = largeRumble;
        }
        report[8] = r;
        report[9] = g;
        report[10] = b;

        uint crc = ComputeBluetoothHidCrc32(report.AsSpan(0, 74));
        report[74] = (byte)(crc & 0xFF);
        report[75] = (byte)((crc >> 8) & 0xFF);
        report[76] = (byte)((crc >> 16) & 0xFF);
        report[77] = (byte)((crc >> 24) & 0xFF);
        return report;
    }

    public static byte[] BuildDualSenseUsbReport(byte r, byte g, byte b, byte smallRumble = 0, byte largeRumble = 0, bool ledOnly = false)
    {
        var report = new byte[48];
        report[0] = 0x02;
        // valid_flag0 = 0x00 in ledOnly mode so game haptics, rumble motors, and adaptive triggers are NEVER disturbed!
        report[1] = ledOnly ? (byte)0x00 : (byte)0x03;
        report[2] = 0x04; // valid_flag1: DS_OUTPUT_VALID_FLAG1_LIGHTBAR_CONTROL_ENABLE
        if (!ledOnly)
        {
            report[3] = smallRumble;
            report[4] = largeRumble;
        }
        report[39] = 0x02; // valid_flag2: DS_OUTPUT_VALID_FLAG2_LIGHTBAR_SETUP_CONTROL_ENABLE (clears game fade lock)
        report[42] = 0x02; // lightbar_setup: DS_OUTPUT_LIGHTBAR_SETUP_LIGHT_OUT
        report[45] = r;
        report[46] = g;
        report[47] = b;
        return report;
    }

    public static byte[] BuildDualSenseBluetoothReport(byte r, byte g, byte b, byte smallRumble = 0, byte largeRumble = 0, bool ledOnly = false)
    {
        var report = new byte[78];
        report[0] = 0x31;
        report[1] = 0x02; // Tag
        // valid_flag0 = 0x00 in ledOnly mode so game haptics, rumble motors, and adaptive triggers are NEVER disturbed!
        report[2] = ledOnly ? (byte)0x00 : (byte)0x03;
        report[3] = 0x04; // valid_flag1: DS_OUTPUT_VALID_FLAG1_LIGHTBAR_CONTROL_ENABLE
        if (!ledOnly)
        {
            report[4] = smallRumble;
            report[5] = largeRumble;
        }
        report[40] = 0x02; // valid_flag2: DS_OUTPUT_VALID_FLAG2_LIGHTBAR_SETUP_CONTROL_ENABLE
        report[43] = 0x02; // lightbar_setup: DS_OUTPUT_LIGHTBAR_SETUP_LIGHT_OUT
        report[46] = r;
        report[47] = g;
        report[48] = b;

        uint crc = ComputeBluetoothHidCrc32(report.AsSpan(0, 74));
        report[74] = (byte)(crc & 0xFF);
        report[75] = (byte)((crc >> 8) & 0xFF);
        report[76] = (byte)((crc >> 16) & 0xFF);
        report[77] = (byte)((crc >> 24) & 0xFF);
        return report;
    }

    /// <summary>
    /// Standard PlayStation Bluetooth HID output CRC-32 with 0xA2 header seed byte.
    /// </summary>
    public static uint ComputeBluetoothHidCrc32(ReadOnlySpan<byte> payloadWithoutCrc)
    {
        uint crc = 0xFFFFFFFF;
        crc = UpdateCrc(crc, 0xA2);
        for (int i = 0; i < payloadWithoutCrc.Length; i++)
            crc = UpdateCrc(crc, payloadWithoutCrc[i]);
        return ~crc;
    }

    private static uint UpdateCrc(uint crc, byte b) => (crc >> 8) ^ Crc32Table[(crc ^ b) & 0xFF];

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            table[i] = c;
        }
        return table;
    }
}

/// <summary>
/// Real hardware RGB Lightbar &amp; Rumble control for DualShock 4 and DualSense / DualSense Edge controllers.
/// </summary>
internal static class PlayStationControlBackend
{
    public static async Task<(bool Success, string Message)> ApplyLightbarAsync(
        ConfigurableDevice device,
        DeviceConfigSettings config,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(device.HidPath) || !device.VendorId.HasValue || !device.ProductId.HasValue)
            return (false, UiText.Get("Контроллер не подключён."));

        var (r, g, b) = config.RgbMode == RgbEffectMode.Off
            ? ((byte)0, (byte)0, (byte)0)
            : LogitechHidppControlBackend.ParseHexColor(config.RgbColorHex, config.RgbBrightness);

        // Always use ledOnly: true so setting/re-asserting the lightbar never interrupts game vibration or triggers!
        bool ok = await SendReportAsync(device, r, g, b, smallRumble: 0, largeRumble: 0, ledOnly: true, ct);
        return ok
            ? (true, config.LockRgbInGames
                ? UiText.Get("Цвет световой панели обновлён и закреплён для игр")
                : UiText.Get("Цвет световой панели контроллера обновлён"))
            : (false, UiText.Get("Не удалось отправить команду на контроллер."));
    }

    public static Task<bool> ReassertLightbarSilentAsync(
        ConfigurableDevice device,
        DeviceConfigSettings config,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(device.HidPath) || !device.VendorId.HasValue || !device.ProductId.HasValue)
            return Task.FromResult(false);

        var (r, g, b) = config.RgbMode == RgbEffectMode.Off
            ? ((byte)0, (byte)0, (byte)0)
            : LogitechHidppControlBackend.ParseHexColor(config.RgbColorHex, config.RgbBrightness);

        return SendReportAsync(device, r, g, b, smallRumble: 0, largeRumble: 0, ledOnly: true, ct);
    }

    public static async Task<bool> TestRumbleAsync(ConfigurableDevice device, DeviceConfigSettings? config, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(device.HidPath))
            return false;

        var (r, g, b) = config is { RgbConfigured: true, RgbMode: not RgbEffectMode.Off }
            ? LogitechHidppControlBackend.ParseHexColor(config.RgbColorHex, config.RgbBrightness)
            : ((byte)0, (byte)168, (byte)255);

        bool started = await SendReportAsync(device, r, g, b, smallRumble: 140, largeRumble: 180, ledOnly: false, ct);
        if (!started) return false;

        await Task.Delay(340, ct);
        await SendReportAsync(device, r, g, b, smallRumble: 0, largeRumble: 0, ledOnly: false, ct);
        return true;
    }

    private static async Task<bool> SendReportAsync(
        ConfigurableDevice device,
        byte r, byte g, byte b,
        byte smallRumble, byte largeRumble,
        bool ledOnly,
        CancellationToken ct)
    {
        try
        {
            using var handle = HidNative.CreateFile(
                device.HidPath!,
                HidNative.GENERIC_WRITE,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero,
                HidNative.OPEN_EXISTING,
                HidNative.FILE_FLAG_OVERLAPPED,
                IntPtr.Zero);

            if (handle.IsInvalid)
                return false;

            bool isBt = device.ConnectionType is ConnectionType.BluetoothClassic or ConnectionType.BluetoothLE ||
                        device.HidPath!.Contains("00001124-", StringComparison.OrdinalIgnoreCase);

            byte[] report;
            if (PlayStationReportParser.IsDualSense(device.VendorId!.Value, device.ProductId!.Value))
            {
                report = isBt
                    ? PlayStationOutputBuilder.BuildDualSenseBluetoothReport(r, g, b, smallRumble, largeRumble, ledOnly)
                    : PlayStationOutputBuilder.BuildDualSenseUsbReport(r, g, b, smallRumble, largeRumble, ledOnly);
            }
            else
            {
                report = isBt
                    ? PlayStationOutputBuilder.BuildDualShock4BluetoothReport(r, g, b, smallRumble, largeRumble, ledOnly)
                    : PlayStationOutputBuilder.BuildDualShock4UsbReport(r, g, b, smallRumble, largeRumble, ledOnly);
            }

            using var stream = new FileStream(handle, FileAccess.Write, report.Length, isAsync: true);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(500);
            await stream.WriteAsync(report, 0, report.Length, cts.Token);
            return true;
        }
        catch (Exception ex)
        {
            LogService.Warn($"PlayStation output report warning: {ex.Message}");
            return false;
        }
    }
}
