using WirelessBatteryMonitor.Localization;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services;

/// <summary>
/// Pure, deterministic device deduplication and reading merger.
/// Merges readings from multiple Windows APIs (PnP Bluetooth, GATT, Direct HID, Logitech HID++, XInput)
/// into a single unified WirelessDevice per physical peripheral so the same device is never duplicated.
/// </summary>
public static class DeviceMerger
{
    public static List<WirelessDevice> Merge(
        IEnumerable<DeviceReading> readings,
        IReadOnlyDictionary<string, WirelessDevice>? previousDevices = null,
        DateTimeOffset? nowOverride = null)
    {
        var now = nowOverride ?? DateTimeOffset.Now;
        var groups = new List<MergedBucket>();

        foreach (var r in readings)
        {
            var match = FindMatchingBucket(groups, r);
            if (match is null)
            {
                match = new MergedBucket();
                groups.Add(match);
            }
            match.Add(r);
        }

        // Cross-merge Xbox XInput bucket with an active Bluetooth Xbox controller bucket if there is an unambiguous 1-to-1 match
        TryMergeUnambiguousXboxXInput(groups);

        var merged = new List<WirelessDevice>(groups.Count);
        foreach (var bucket in groups)
        {
            var dev = bucket.Build(now);

            // Strictly exclude purely wired devices (no wireless link and wired-only power) from battery monitoring!
            if (dev.ConnectionType == ConnectionType.WiredUsb || dev.BatteryStatus == BatteryStatus.WiredNoBattery)
                continue;

            if (previousDevices is not null && previousDevices.TryGetValue(dev.Id, out var prev))
            {
                // Preserve LastBatteryUpdated when battery percentage hasn't changed
                if (dev.BatteryPercent.HasValue && prev.BatteryPercent == dev.BatteryPercent && prev.LastBatteryUpdated.HasValue)
                {
                    dev.LastBatteryUpdated = prev.LastBatteryUpdated;
                }
            }
            merged.Add(dev);
        }

        // Sort: connected first, then known battery before unknown, then alphabetically
        merged.Sort((a, b) =>
        {
            int c = b.IsConnected.CompareTo(a.IsConnected);
            if (c != 0) return c;
            int hasBatt = b.BatteryPercent.HasValue.CompareTo(a.BatteryPercent.HasValue);
            if (hasBatt != 0) return hasBatt;
            return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        });

        return merged;
    }

    private static MergedBucket? FindMatchingBucket(List<MergedBucket> groups, DeviceReading r)
    {
        foreach (var g in groups)
        {
            // Multi-slot USB receiver children (e.g. Logitech Unifying/LIGHTSPEED slots) share one USB ContainerId,
            // so only match them by their exact FallbackId (slot ID)!
            if (r.IsMultiSlotReceiverChild || g.IsMultiSlotReceiverChild)
            {
                if (!string.IsNullOrEmpty(r.FallbackId) &&
                    g.FallbackIds.Contains(r.FallbackId))
                {
                    return g;
                }
                continue;
            }

            // 1. Match by Bluetooth MAC address (strongest physical identity)
            if (r.BluetoothAddress is > 0 && g.BluetoothAddress == r.BluetoothAddress)
                return g;

            // 2. Match by Windows PnP ContainerId GUID (links Bluetooth AEP + PnP + GATT + HID seamlessly!)
            if (r.ContainerId.HasValue && r.ContainerId != Guid.Empty && g.ContainerId == r.ContainerId)
                return g;

            // 3. Match by identical VID + PID + non-empty SerialNumber
            if (r.VendorId.HasValue && r.ProductId.HasValue && !string.IsNullOrWhiteSpace(r.SerialNumber) &&
                g.VendorId == r.VendorId && g.ProductId == r.ProductId &&
                string.Equals(g.SerialNumber, r.SerialNumber, StringComparison.OrdinalIgnoreCase))
            {
                return g;
            }

            // 4. Match by FallbackId
            if (!string.IsNullOrEmpty(r.FallbackId) && g.FallbackIds.Contains(r.FallbackId))
                return g;
        }

        return null;
    }

    private static void TryMergeUnambiguousXboxXInput(List<MergedBucket> groups)
    {
        var xinputBuckets = groups
            .Where(g => g.FallbackIds.Any(id => id.StartsWith("xinput:", StringComparison.OrdinalIgnoreCase)) &&
                        !g.BluetoothAddress.HasValue && !g.ContainerId.HasValue)
            .ToList();

        var btXboxBuckets = groups
            .Where(g => (g.BluetoothAddress.HasValue || g.ContainerId.HasValue) &&
                        g.IsConnected &&
                        g.DeviceType == DeviceType.Gamepad &&
                        (g.VendorId == 0x045E || g.BestName.Contains("xbox", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (xinputBuckets.Count == 1 && btXboxBuckets.Count == 1)
        {
            var xBucket = xinputBuckets[0];
            var btBucket = btXboxBuckets[0];
            foreach (var reading in xBucket.Readings)
                btBucket.Add(reading);
            groups.Remove(xBucket);
        }
    }

    private sealed class MergedBucket
    {
        public List<DeviceReading> Readings { get; } = new();
        public HashSet<string> FallbackIds { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ulong? BluetoothAddress { get; private set; }
        public Guid? ContainerId { get; private set; }
        public ushort? VendorId { get; private set; }
        public ushort? ProductId { get; private set; }
        public string? SerialNumber { get; private set; }
        public bool IsMultiSlotReceiverChild { get; private set; }
        public bool IsConnected { get; private set; }
        public DeviceType DeviceType { get; private set; } = DeviceType.Other;
        public string BestName { get; private set; } = UiText.Get("Беспроводное устройство");
        private int _bestNamePriority = -1;

        public void Add(DeviceReading r)
        {
            Readings.Add(r);

            if (!string.IsNullOrWhiteSpace(r.FallbackId))
                FallbackIds.Add(r.FallbackId);

            if (r.IsMultiSlotReceiverChild)
                IsMultiSlotReceiverChild = true;

            if (r.BluetoothAddress is > 0 && !BluetoothAddress.HasValue)
                BluetoothAddress = r.BluetoothAddress;

            if (r.ContainerId.HasValue && r.ContainerId != Guid.Empty && !ContainerId.HasValue)
                ContainerId = r.ContainerId;

            if (r.VendorId.HasValue && !VendorId.HasValue)
                VendorId = r.VendorId;

            if (r.ProductId.HasValue && !ProductId.HasValue)
                ProductId = r.ProductId;

            if (!string.IsNullOrWhiteSpace(r.SerialNumber) && string.IsNullOrWhiteSpace(SerialNumber))
                SerialNumber = r.SerialNumber;

            if (r.IsConnected)
                IsConnected = true;

            if (r.DeviceType != DeviceType.Other && DeviceType == DeviceType.Other)
                DeviceType = r.DeviceType;
            else if (r.DeviceType == DeviceType.Gamepad && DeviceType != DeviceType.Gamepad)
                DeviceType = DeviceType.Gamepad;

            if (!string.IsNullOrWhiteSpace(r.Name) && r.NamePriority > _bestNamePriority)
            {
                BestName = r.Name.Trim();
                _bestNamePriority = r.NamePriority;
            }
        }

        public WirelessDevice Build(DateTimeOffset now)
        {
            string canonicalId = DetermineCanonicalId();

            // Select best battery reading (highest confidence, connected readings preferred)
            DeviceReading? bestBatt = Readings
                .Where(r => r.BatteryPercent.HasValue || r.BatteryStatus == BatteryStatus.WiredNoBattery)
                .OrderByDescending(r => r.IsConnected)
                .ThenByDescending(r => r.BatteryConfidence)
                .FirstOrDefault();

            // If device is disconnected, never report stale battery percentage as live
            int? batteryPercent = IsConnected ? bestBatt?.BatteryPercent : null;
            BatteryStatus batteryStatus = IsConnected
                ? (bestBatt?.BatteryStatus ?? BatteryStatus.Unknown)
                : BatteryStatus.Unknown;

            // Determine best connection type (prefer active connected reading, prefer Bluetooth/Dongle over Unknown)
            ConnectionType connType = Readings
                .OrderByDescending(r => r.IsConnected)
                .ThenByDescending(r => r.ConnectionType != ConnectionType.Unknown)
                .ThenByDescending(r => r.ConnectionType is ConnectionType.BluetoothLE or ConnectionType.BluetoothClassic or ConnectionType.Radio24Ghz or ConnectionType.UsbDongle)
                .Select(r => r.ConnectionType)
                .FirstOrDefault();

            string sourceProvider = bestBatt is not null && IsConnected
                ? bestBatt.ProviderName
                : Readings.FirstOrDefault(r => r.IsConnected)?.ProviderName ?? Readings.FirstOrDefault()?.ProviderName ?? string.Empty;

            return new WirelessDevice
            {
                Id = canonicalId,
                ContainerId = ContainerId,
                BluetoothAddress = BluetoothAddress,
                VendorId = VendorId,
                ProductId = ProductId,
                SerialNumber = SerialNumber,
                Name = BestName,
                DeviceType = DeviceType,
                ConnectionType = connType,
                BatteryPercent = batteryPercent,
                BatteryStatus = batteryStatus,
                IsConnected = IsConnected,
                SourceProvider = sourceProvider,
                BatteryConfidence = IsConnected ? (bestBatt?.BatteryConfidence ?? 0) : 0,
                LastUpdated = now,
                LastBatteryUpdated = batteryPercent.HasValue ? now : null,
                IsMultiSlotReceiverChild = IsMultiSlotReceiverChild
            };
        }

        private string DetermineCanonicalId()
        {
            if (IsMultiSlotReceiverChild)
                return FallbackIds.FirstOrDefault() ?? $"usb:{VendorId:x4}:{ProductId:x4}";

            if (BluetoothAddress is > 0)
                return $"bt:{BluetoothAddress.Value:x12}";

            if (ContainerId.HasValue && ContainerId != Guid.Empty)
                return $"container:{ContainerId.Value:N}";

            if (VendorId.HasValue && ProductId.HasValue && !string.IsNullOrWhiteSpace(SerialNumber))
                return $"hid:{VendorId.Value:x4}:{ProductId.Value:x4}:{SerialNumber.ToLowerInvariant()}";

            return FallbackIds.FirstOrDefault() ?? $"dev:{BestName.ToLowerInvariant()}";
        }
    }
}
