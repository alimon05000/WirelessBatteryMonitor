using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public class NotificationPolicyTests
{
    private static WirelessDevice MakeDevice(int percent, BatteryStatus status = BatteryStatus.Discharging) => new()
    {
        Id = "bt:112233445566",
        Name = "DualSense",
        IsConnected = true,
        BatteryPercent = percent,
        BatteryStatus = status
    };

    [Fact]
    public void Policy_FiresOnceAtThreshold_NoSpamUntilRecovery()
    {
        var policy = new NotificationPolicy();
        var settings = new AppSettings
        {
            NotificationsEnabled = true,
            LowBatteryThreshold = 20,
            CriticalBatteryThreshold = 10,
            NotifyOnCriticalBattery = true
        };

        Assert.Equal(BatteryAlertKind.None, policy.EvaluateBattery(MakeDevice(25), settings));
        Assert.Equal(BatteryAlertKind.Low, policy.EvaluateBattery(MakeDevice(20), settings));
        Assert.Equal(BatteryAlertKind.None, policy.EvaluateBattery(MakeDevice(19), settings));
        Assert.Equal(BatteryAlertKind.None, policy.EvaluateBattery(MakeDevice(20), settings));

        // Drops to critical 10% -> fires Critical once
        Assert.Equal(BatteryAlertKind.Critical, policy.EvaluateBattery(MakeDevice(10), settings));
        Assert.Equal(BatteryAlertKind.None, policy.EvaluateBattery(MakeDevice(9), settings));

        // Charges up above hysteresis (25%) -> resets latch
        Assert.Equal(BatteryAlertKind.None, policy.EvaluateBattery(MakeDevice(25, BatteryStatus.Charging), settings));
        Assert.Equal(BatteryAlertKind.None, policy.EvaluateBattery(MakeDevice(30, BatteryStatus.Discharging), settings));

        // Drops again to 20% -> fires Low again cleanly
        Assert.Equal(BatteryAlertKind.Low, policy.EvaluateBattery(MakeDevice(20, BatteryStatus.Discharging), settings));
    }

    [Fact]
    public void Policy_DoesNotFireWhenChargingOrDisabled()
    {
        var policy = new NotificationPolicy();
        var settings = new AppSettings { NotificationsEnabled = true, LowBatteryThreshold = 20 };

        Assert.Equal(BatteryAlertKind.None, policy.EvaluateBattery(MakeDevice(15, BatteryStatus.Charging), settings));

        settings.NotificationsEnabled = false;
        Assert.Equal(BatteryAlertKind.None, policy.EvaluateBattery(MakeDevice(10, BatteryStatus.Discharging), settings));
    }
}
