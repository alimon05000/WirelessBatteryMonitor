using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services;

/// <summary>
/// Represents a single hardware discovery/battery reading from one provider.
/// Multiple readings for the same physical device are merged by DeviceMonitorService.
/// </summary>
public sealed class DeviceReading
{
    public string ProviderName { get; init; } = string.Empty;

    /// <summary>
    /// Suggested canonical ID if no MAC or ContainerId is available.
    /// </summary>
    public string FallbackId { get; init; } = string.Empty;

    public Guid? ContainerId { get; init; }

    public ulong? BluetoothAddress { get; init; }

    public ushort? VendorId { get; init; }

    public ushort? ProductId { get; init; }

    public string? SerialNumber { get; init; }

    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Name specificity priority (higher overrides generic OS names like "Wireless Controller" or "HID-compliant game controller").
    /// </summary>
    public int NamePriority { get; init; } = 10;

    public DeviceType DeviceType { get; init; } = DeviceType.Other;

    public ConnectionType ConnectionType { get; init; } = ConnectionType.Unknown;

    public int? BatteryPercent { get; init; }

    public BatteryStatus BatteryStatus { get; init; } = BatteryStatus.Unknown;

    /// <summary>
    /// Confidence score for the battery reading (e.g., 100 = direct exact %, 80 = voltage curve, 40 = coarse XInput bucket, 0 = unknown).
    /// </summary>
    public int BatteryConfidence { get; init; }

    public bool IsConnected { get; init; }

    public bool IsMultiSlotReceiverChild { get; init; }
}
