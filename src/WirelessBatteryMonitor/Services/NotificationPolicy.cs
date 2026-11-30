using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services;

public enum BatteryAlertKind
{
    None = 0,
    Low = 1,
    Critical = 2
}

/// <summary>
/// Pure, unit-testable notification deduplication &amp; hysteresis policy.
/// Guarantees a single alert per threshold crossing until battery recovers above the threshold.
/// </summary>
public sealed class NotificationPolicy
{
    private const int HysteresisMargin = 3;

    private readonly Dictionary<string, DeviceAlertState> _states = new(StringComparer.OrdinalIgnoreCase);

    public BatteryAlertKind EvaluateBattery(WirelessDevice device, AppSettings settings)
    {
        if (!settings.NotificationsEnabled || !device.IsConnected || !device.BatteryPercent.HasValue)
            return BatteryAlertKind.None;

        int pct = device.BatteryPercent.Value;
        int lowThreshold = Math.Clamp(settings.LowBatteryThreshold, 5, 50);
        int criticalThreshold = Math.Clamp(settings.CriticalBatteryThreshold, 3, Math.Min(25, lowThreshold));

        if (!_states.TryGetValue(device.Id, out var state))
        {
            state = new DeviceAlertState();
            _states[device.Id] = state;
        }

        // If charging or level rose safely above threshold + hysteresis, reset the corresponding latched flags
        if (device.IsCharging || pct > lowThreshold + HysteresisMargin)
        {
            state.LowNotified = false;
        }

        if (device.IsCharging || pct > criticalThreshold + HysteresisMargin)
        {
            state.CriticalNotified = false;
        }

        // Do not alert while plugged in / charging
        if (device.IsCharging || device.BatteryStatus == BatteryStatus.Full)
            return BatteryAlertKind.None;

        // Critical alert (default 10%) takes precedence when enabled
        if (settings.NotifyOnCriticalBattery && pct <= criticalThreshold && !state.CriticalNotified)
        {
            state.CriticalNotified = true;
            state.LowNotified = true; // Avoid firing both critical and low back-to-back
            return BatteryAlertKind.Critical;
        }

        // Low battery alert (default 20% or custom threshold)
        if (pct <= lowThreshold && !state.LowNotified)
        {
            state.LowNotified = true;
            return BatteryAlertKind.Low;
        }

        return BatteryAlertKind.None;
    }

    public void ResetDevice(string deviceId)
    {
        _states.Remove(deviceId);
    }

    private sealed class DeviceAlertState
    {
        public bool LowNotified { get; set; }
        public bool CriticalNotified { get; set; }
    }
}
