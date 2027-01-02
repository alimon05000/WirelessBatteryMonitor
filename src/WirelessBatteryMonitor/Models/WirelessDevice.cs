using WirelessBatteryMonitor.Localization;
namespace WirelessBatteryMonitor.Models;

/// <summary>
/// Represents a unified, deduplicated wireless (or battery-reporting) peripheral device.
/// </summary>
public sealed class WirelessDevice
{
    /// <summary>
    /// Canonical stable identifier used for deduplication and persisting user preferences.
    /// Examples: "bt:7020846e48ec", "logitech:c53f:slot1", "hid:054c:09cc:...", "xinput:0".
    /// </summary>
    public string Id { get; set; } = string.Empty;

    public Guid? ContainerId { get; set; }

    public ulong? BluetoothAddress { get; set; }

    public ushort? VendorId { get; set; }

    public ushort? ProductId { get; set; }

    public string? SerialNumber { get; set; }

    public string Name { get; set; } = UiText.Get("Неизвестное устройство");

    public DeviceType DeviceType { get; set; } = DeviceType.Other;

    public ConnectionType ConnectionType { get; set; } = ConnectionType.Unknown;

    /// <summary>
    /// Real battery percentage (0–100), or null when Windows/device APIs do not report battery level.
    /// Never fabricated.
    /// </summary>
    public int? BatteryPercent { get; set; }

    public BatteryStatus BatteryStatus { get; set; } = BatteryStatus.Unknown;

    public bool IsCharging => BatteryStatus == BatteryStatus.Charging;

    public bool IsConnected { get; set; }

    /// <summary>
    /// Human-readable source that provided the latest battery reading (for diagnostics &amp; transparency).
    /// </summary>
    public string SourceProvider { get; set; } = string.Empty;

    /// <summary>
    /// Confidence score of the current battery source (higher wins during merging).
    /// </summary>
    public int BatteryConfidence { get; set; }

    public DateTimeOffset LastUpdated { get; set; } = DateTimeOffset.Now;

    public DateTimeOffset? LastBatteryUpdated { get; set; }

    /// <summary>
    /// True when the device supports multiple logical sub-devices under one USB dongle container
    /// (e.g. Logitech Unifying/Bolt/LIGHTSPEED receiver), so deduplication must not merge distinct slots by ContainerId.
    /// </summary>
    public bool IsMultiSlotReceiverChild { get; set; }

    public string FormattedMacAddress => BluetoothAddress is { } addr && addr != 0
        ? string.Join(":", Enumerable.Range(0, 6).Select(i => ((addr >> (40 - i * 8)) & 0xFF).ToString("X2")))
        : string.Empty;

    public WirelessDevice Clone() => (WirelessDevice)MemberwiseClone();
}
