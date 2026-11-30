using Windows.Gaming.Input;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Services.Providers;

/// <summary>
/// Detects Xbox wireless/wired controllers via Windows.Gaming.Input (precise BatteryReport when supported)
/// and XInput 1.4 (XInputGetBatteryInformation) fallback.
/// </summary>
internal sealed class XboxGamepadProvider : IDeviceProvider
{
    public string Name => "Xbox Gamepad (Gaming.Input / XInput)";

    public Task<IReadOnlyList<DeviceReading>> PollAsync(CancellationToken cancellationToken)
        => Task.Run<IReadOnlyList<DeviceReading>>(() => PollSync(cancellationToken), cancellationToken);

    private static List<DeviceReading> PollSync(CancellationToken cancellationToken)
    {
        var results = new List<DeviceReading>();
        var coveredSlots = new HashSet<int>();

        // 1. Try Windows.Gaming.Input.Gamepad first (supports exact mWh battery reports & charging state)
        try
        {
            var gamepads = Gamepad.Gamepads;
            for (int i = 0; i < gamepads.Count; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                var gp = gamepads[i];
                var report = gp.TryGetBatteryReport();
                if (report is null)
                    continue;

                int? percent = null;
                BatteryStatus status = BatteryStatus.Unknown;
                int confidence = 0;

                if (report.Status == Windows.System.Power.BatteryStatus.NotPresent)
                {
                    status = BatteryStatus.WiredNoBattery;
                }
                else if (report.RemainingCapacityInMilliwattHours.HasValue &&
                         report.FullChargeCapacityInMilliwattHours.HasValue &&
                         report.FullChargeCapacityInMilliwattHours.Value > 0)
                {
                    double ratio = (double)report.RemainingCapacityInMilliwattHours.Value /
                                   report.FullChargeCapacityInMilliwattHours.Value;
                    percent = (int)Math.Clamp(Math.Round(ratio * 100.0), 0, 100);
                    status = report.Status switch
                    {
                        Windows.System.Power.BatteryStatus.Charging => BatteryStatus.Charging,
                        Windows.System.Power.BatteryStatus.Discharging => BatteryStatus.Discharging,
                        Windows.System.Power.BatteryStatus.Idle => percent >= 98 ? BatteryStatus.Full : BatteryStatus.Discharging,
                        _ => BatteryStatus.Unknown
                    };
                    confidence = 95;
                }

                // If Windows.Gaming.Input didn't yield a percent, still try XInput slot i for battery bucket
                if (!percent.HasValue && status != BatteryStatus.WiredNoBattery)
                {
                    var xinputBatt = TryReadXInputSlot((uint)i);
                    if (xinputBatt.HasValue)
                    {
                        percent = xinputBatt.Value.Percent;
                        status = xinputBatt.Value.Status;
                        confidence = xinputBatt.Value.Confidence;
                    }
                }

                coveredSlots.Add(i);

                string label = gamepads.Count == 1 ? "Xbox Wireless Controller" : $"Xbox Controller #{i + 1}";
                results.Add(new DeviceReading
                {
                    ProviderName = confidence >= 90 ? "Windows.Gaming.Input" : "XInput",
                    FallbackId = $"xinput:{i}",
                    VendorId = 0x045E,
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

        // 2. Fallback: XInput 1.4 slots 0..3 not covered above (e.g., Xbox 360 Wireless Receiver)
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
                    VendorId = 0x045E,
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

    private static (int? Percent, BatteryStatus Status, int Confidence)? TryReadXInputSlot(uint slot)
    {
        if (XInputNative.XInputGetBatteryInformation(slot, XInputNative.BATTERY_DEVTYPE_GAMEPAD, out var info) != XInputNative.ERROR_SUCCESS)
            return null;

        if (info.BatteryType == XInputNative.BATTERY_TYPE_DISCONNECTED)
            return null;

        if (info.BatteryType == XInputNative.BATTERY_TYPE_WIRED)
            return (null, BatteryStatus.WiredNoBattery, 10);

        if (info.BatteryType == XInputNative.BATTERY_TYPE_UNKNOWN)
            return (null, BatteryStatus.Unknown, 0);

        int? pct = info.BatteryLevel switch
        {
            XInputNative.BATTERY_LEVEL_FULL => 100,
            XInputNative.BATTERY_LEVEL_MEDIUM => 65,
            XInputNative.BATTERY_LEVEL_LOW => 25,
            XInputNative.BATTERY_LEVEL_EMPTY => 5,
            _ => null
        };

        return pct.HasValue
            ? (pct.Value, BatteryStatus.Discharging, 45)
            : (null, BatteryStatus.Unknown, 0);
    }

    public void Dispose()
    {
    }
}
