using Windows.Gaming.Input;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Providers.Parsers;

namespace WirelessBatteryMonitor.Services.Providers;

/// <summary>
/// Detects Xbox wireless/wired controllers via:
/// 1) Direct Bluetooth HID Report ID 0x04 bitfield parsing (fixes Windows clamping 0x84 critical -> 100%),
/// 2) Windows.Gaming.Input BatteryReport cross-checked against XInput 1.4 (prevents frozen WGI 100% masking Low/Empty drops),
/// 3) XInput 1.4 fallback for Xbox 360 / Xbox Wireless Adapter slots.
/// </summary>
internal sealed class XboxGamepadProvider : IDeviceProvider
{
    private const ushort UsagePageGenericDevice = 0x06;
    private const ushort UsageBatteryStrength = 0x20;

    public string Name => "Xbox Gamepad (HID 0x04 / Gaming.Input / XInput)";

    public Task<IReadOnlyList<DeviceReading>> PollAsync(CancellationToken cancellationToken)
        => Task.Run<IReadOnlyList<DeviceReading>>(() => PollSync(cancellationToken), cancellationToken);

    private static List<DeviceReading> PollSync(CancellationToken cancellationToken)
    {
        var results = new List<DeviceReading>();
        var coveredSlots = new HashSet<int>();

        // 0. Direct Xbox Bluetooth HID Battery Report (0x04) reader (exact bitfield decoding — never mis-scales 0x84..0x9B!)
        try
        {
            PollXboxBluetoothHidReports(results, cancellationToken);
        }
        catch (Exception ex)
        {
            LogService.Warn($"Xbox Bluetooth HID 0x04 read warning: {ex.Message}");
        }

        // 1. Query Windows.Gaming.Input AND cross-check with XInput 1.4 for each active gamepad
        try
        {
            var gamepads = Gamepad.Gamepads;
            for (int i = 0; i < gamepads.Count; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                var gp = gamepads[i];
                var report = gp.TryGetBatteryReport();
                var xinputBatt = TryReadXInputSlot((uint)i);

                int? wgiPercent = null;
                BatteryStatus wgiStatus = BatteryStatus.Unknown;
                int? wgiChargeRate = report?.ChargeRateInMilliwatts;

                if (report is not null)
                {
                    if (report.Status == Windows.System.Power.BatteryStatus.NotPresent)
                    {
                        wgiStatus = BatteryStatus.WiredNoBattery;
                    }
                    else if (report.RemainingCapacityInMilliwattHours.HasValue &&
                             report.FullChargeCapacityInMilliwattHours.HasValue &&
                             report.FullChargeCapacityInMilliwattHours.Value > 0)
                    {
                        double ratio = (double)report.RemainingCapacityInMilliwattHours.Value /
                                       report.FullChargeCapacityInMilliwattHours.Value;
                        wgiPercent = (int)Math.Clamp(Math.Round(ratio * 100.0), 0, 100);
                        wgiStatus = report.Status switch
                        {
                            Windows.System.Power.BatteryStatus.Charging => BatteryStatus.Charging,
                            Windows.System.Power.BatteryStatus.Discharging => BatteryStatus.Discharging,
                            Windows.System.Power.BatteryStatus.Idle => wgiPercent >= 98 ? BatteryStatus.Full : BatteryStatus.Discharging,
                            _ => BatteryStatus.Unknown
                        };
                    }
                }

                var (percent, status, confidence, sourceName) = XboxBatteryParser.ReconcileWgiAndXInput(
                    wgiPercent,
                    wgiStatus,
                    wgiChargeRate,
                    xinputBatt);

                coveredSlots.Add(i);

                string label = gamepads.Count == 1 ? "Xbox Wireless Controller" : $"Xbox Controller #{i + 1}";
                results.Add(new DeviceReading
                {
                    ProviderName = sourceName,
                    FallbackId = $"xinput:{i}",
                    VendorId = XboxBatteryParser.MicrosoftVendorId,
                    Name = label,
                    NamePriority = 45,
                    DeviceType = DeviceType.Gamepad,
                    ConnectionType = status == BatteryStatus.WiredNoBattery
                        ? ConnectionType.WiredUsb
                        : ConnectionType.XboxWireless,
                    BatteryPercent = percent,
                    BatteryStatus = status,
                    BatteryConfidence = confidence,
                    IsConnected = true
                });
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"Windows.Gaming.Input query warning: {ex.Message}");
        }

        // 2. Fallback: XInput 1.4 slots 0..3 not covered above (e.g., Xbox 360 Wireless Receiver / Xbox Adapter)
        try
        {
            for (uint slot = 0; slot < 4; slot++)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;
                if (coveredSlots.Contains((int)slot))
                    continue;

                if (XInputNative.XInputGetState(slot, out _) != XInputNative.ERROR_SUCCESS)
                    continue;

                var batt = TryReadXInputSlot(slot);
                string label = slot == 0 ? "Xbox Controller" : $"Xbox Controller #{slot + 1}";

                results.Add(new DeviceReading
                {
                    ProviderName = "XInput 1.4",
                    FallbackId = $"xinput:{slot}",
                    VendorId = XboxBatteryParser.MicrosoftVendorId,
                    Name = label,
                    NamePriority = 40,
                    DeviceType = DeviceType.Gamepad,
                    ConnectionType = batt?.Status == BatteryStatus.WiredNoBattery
                        ? ConnectionType.WiredUsb
                        : ConnectionType.XboxWireless,
                    BatteryPercent = batt?.Percent,
                    BatteryStatus = batt?.Status ?? BatteryStatus.Unknown,
                    BatteryConfidence = batt?.Confidence ?? 0,
                    IsConnected = true
                });
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"XInput 1.4 query warning: {ex.Message}");
        }

        return results;
    }

    private static void PollXboxBluetoothHidReports(List<DeviceReading> results, CancellationToken cancellationToken)
    {
        var hidDevices = HidNative.GetCachedHidDevices();
        var handledContainers = new HashSet<Guid>();

        foreach (var dev in hidDevices)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            if (!XboxBatteryParser.IsXboxController(dev.VendorId, dev.ProductId))
                continue;

            bool isBt = dev.DevicePath.Contains("00001124-", StringComparison.OrdinalIgnoreCase) ||
                        dev.DevicePath.Contains("bthle", StringComparison.OrdinalIgnoreCase);
            if (!isBt)
                continue;

            if (dev.ContainerId.HasValue && handledContainers.Contains(dev.ContainerId.Value))
                continue;

            var parsed = TryReadXboxHidBatteryReport(dev);
            if (!parsed.IsValid)
                continue;

            if (dev.ContainerId.HasValue)
                handledContainers.Add(dev.ContainerId.Value);

            bool isBle = dev.DevicePath.Contains("bthle", StringComparison.OrdinalIgnoreCase);
            string name = !string.IsNullOrWhiteSpace(dev.ProductName)
                ? dev.ProductName
                : "Xbox Wireless Controller";

            // Real non-100% or charging hardware telemetry gets high confidence (94); full gets 72
            // (so live BLE GATT Uncached 0x2A19 at 100 still takes precedence when available).
            int confidence = parsed.Status == BatteryStatus.WiredNoBattery
                ? 15
                : (parsed.Status == BatteryStatus.Charging || (parsed.Percent.HasValue && parsed.Percent.Value < 100))
                    ? 94
                    : 72;

            results.Add(new DeviceReading
            {
                ProviderName = "Xbox HID Battery (0x04)",
                FallbackId = dev.ContainerId.HasValue
                    ? $"hidcontainer:{dev.ContainerId.Value:N}"
                    : $"xboxhid:{dev.VendorId:x4}:{dev.ProductId:x4}:{dev.SerialNumber ?? "0"}",
                ContainerId = dev.ContainerId,
                VendorId = dev.VendorId,
                ProductId = dev.ProductId,
                SerialNumber = dev.SerialNumber,
                Name = name,
                NamePriority = 55,
                DeviceType = DeviceType.Gamepad,
                ConnectionType = isBle ? ConnectionType.BluetoothLE : ConnectionType.BluetoothClassic,
                BatteryPercent = parsed.Percent,
                BatteryStatus = parsed.Status,
                BatteryConfidence = confidence,
                IsConnected = true
            });
        }
    }

    private static ParsedBattery TryReadXboxHidBatteryReport(HidNative.HidDeviceInfo dev)
    {
        try
        {
            using var handle = HidNative.CreateFile(
                dev.DevicePath,
                0,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero,
                HidNative.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid)
                return default;

            if (!HidNative.HidD_GetPreparsedData(handle, out IntPtr preparsed) || preparsed == IntPtr.Zero)
                return default;

            try
            {
                if (HidNative.HidP_GetCaps(preparsed, out var caps) != HidNative.HIDP_STATUS_SUCCESS)
                    return default;

                // Try Input report (standard for Xbox Report ID 0x04) then Feature report
                var fromInput = TryReadXboxReportType(handle, preparsed, caps.NumberInputValueCaps, caps.InputReportByteLength, HidNative.HIDP_REPORT_TYPE.HidP_Input);
                if (fromInput.IsValid)
                    return fromInput;

                return TryReadXboxReportType(handle, preparsed, caps.NumberFeatureValueCaps, caps.FeatureReportByteLength, HidNative.HIDP_REPORT_TYPE.HidP_Feature);
            }
            finally
            {
                HidNative.HidD_FreePreparsedData(preparsed);
            }
        }
        catch
        {
            return default;
        }
    }

    private static ParsedBattery TryReadXboxReportType(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        IntPtr preparsed,
        ushort valueCapsCount,
        ushort reportLength,
        HidNative.HIDP_REPORT_TYPE reportType)
    {
        if (valueCapsCount == 0 || reportLength == 0)
            return default;

        var capsArr = new HidNative.HIDP_VALUE_CAPS[valueCapsCount];
        ushort len = valueCapsCount;
        if (HidNative.HidP_GetValueCaps(reportType, capsArr, ref len, preparsed) != HidNative.HIDP_STATUS_SUCCESS)
            return default;

        for (int i = 0; i < len; i++)
        {
            var vc = capsArr[i];
            if (vc.IsRange || vc.UsagePage != UsagePageGenericDevice || vc.Usage != UsageBatteryStrength)
                continue;

            var report = new byte[reportLength];
            report[0] = vc.ReportID;

            bool ok = reportType == HidNative.HIDP_REPORT_TYPE.HidP_Feature
                ? HidNative.HidD_GetFeature(handle, report, (uint)report.Length)
                : HidNative.HidD_GetInputReport(handle, report, (uint)report.Length);

            if (!ok)
                continue;

            if (HidNative.HidP_GetUsageValue(
                    reportType,
                    vc.UsagePage,
                    vc.LinkCollection,
                    vc.Usage,
                    out uint rawVal,
                    preparsed,
                    report,
                    (uint)report.Length) != HidNative.HIDP_STATUS_SUCCESS)
            {
                continue;
            }

            int logicalMax = vc.LogicalMax > vc.LogicalMin ? vc.LogicalMax : 255;
            var parsed = XboxBatteryParser.ParseBluetoothHidBatteryByte((byte)(rawVal & 0xFF), logicalMax);
            if (parsed.IsValid)
                return parsed;
        }

        return default;
    }

    private static (int? Percent, BatteryStatus Status, int Confidence)? TryReadXInputSlot(uint slot)
    {
        if (XInputNative.XInputGetBatteryInformation(slot, XInputNative.BATTERY_DEVTYPE_GAMEPAD, out var info) != XInputNative.ERROR_SUCCESS)
            return null;

        return XboxBatteryParser.ParseXInputBattery(info.BatteryType, info.BatteryLevel);
    }

    public void Dispose()
    {
    }
}
