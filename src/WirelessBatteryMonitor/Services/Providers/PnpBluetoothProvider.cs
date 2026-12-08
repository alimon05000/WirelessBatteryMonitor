using System.Globalization;
using System.Text.RegularExpressions;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Services.Providers;

/// <summary>
/// Discovers all paired/connected Bluetooth Classic and Bluetooth LE devices via Windows.Devices.Enumeration
/// and reads real OS-level battery percentages (DEVPKEY_Device_BatteryLevel) from Windows PnP devnodes
/// (covering Bluetooth HFP headsets, HOGP mice/keyboards, Xbox BLE controllers, AirPods, etc.).
/// </summary>
internal sealed class PnpBluetoothProvider : IDeviceProvider
{
    private static readonly string[] RequestedAepProperties =
    [
        "System.Devices.Aep.IsConnected",
        "System.Devices.Aep.ContainerId",
        "System.Devices.Aep.DeviceAddress",
        "System.Devices.Aep.ProtocolId",
        "System.Devices.Aep.Category"
    ];

    private static readonly Regex VidPidRegex = new(@"VID(?:&0002|_)(?<vid>[0-9A-F]{4}).*?PID(?:&|_)(?<pid>[0-9A-F]{4})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MacFromInstanceRegex = new(@"DEV_(?<mac>[0-9A-F]{12})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public string Name => "Windows Bluetooth & PnP";

    public async Task<IReadOnlyList<DeviceReading>> PollAsync(CancellationToken cancellationToken)
    {
        var readings = new List<DeviceReading>();

        // 1. Scan all PnP devnodes once to collect ContainerId -> (BatteryLevel, CoD, VID/PID, Connected, FriendlyName)
        var pnpByContainer = await Task.Run(() => ScanPnpContainers(cancellationToken), cancellationToken);

        // 2. Enumerate paired Bluetooth Classic & Bluetooth LE devices via Windows.Devices.Enumeration
        var seenContainers = new HashSet<Guid>();
        var seenMacs = new HashSet<ulong>();

        await QueryWinRtBluetoothAsync(
            BluetoothDevice.GetDeviceSelectorFromPairingState(true),
            ConnectionType.BluetoothClassic,
            pnpByContainer,
            readings,
            seenContainers,
            seenMacs,
            cancellationToken);

        await QueryWinRtBluetoothAsync(
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
            ConnectionType.BluetoothLE,
            pnpByContainer,
            readings,
            seenContainers,
            seenMacs,
            cancellationToken);

        // 3. Also include any PnP container that exposes a real DEVPKEY_Device_BatteryLevel
        //    (e.g., Bluetooth device missed by AEP selector, or USB wireless headset reporting PnP battery)
        foreach (var (containerId, info) in pnpByContainer)
        {
            if (seenContainers.Contains(containerId))
                continue;
            if (info.BluetoothAddress.HasValue && seenMacs.Contains(info.BluetoothAddress.Value))
                continue;

            bool isBluetooth = info.IsBluetooth;
            bool hasBattery = info.BatteryPercent.HasValue;

            if (!isBluetooth && !hasBattery)
                continue;

            if (string.IsNullOrWhiteSpace(info.BestName))
                continue;

            if (DeviceClassifier.IsSystemOrAdapterName(info.BestName, info.PrimaryInstanceId))
                continue;

            // Avoid reporting laptop internal system battery (ACPI\PNP0C0A) as a wireless device!
            if (!isBluetooth && info.IsSystemInternalBattery)
                continue;

            var devType = DeviceClassifier.Classify(
                info.BestName,
                info.ClassOfDevice,
                vendorId: info.VendorId,
                productId: info.ProductId);

            string fallbackId = info.BluetoothAddress.HasValue
                ? $"bt:{info.BluetoothAddress.Value:x12}"
                : $"pnp:{containerId:N}";

            bool isXboxPnp = info.VendorId == Parsers.XboxBatteryParser.MicrosoftVendorId ||
                             Parsers.XboxBatteryParser.IsXboxName(info.BestName);
            int pnpConfidence = !info.BatteryPercent.HasValue
                ? 0
                : (isXboxPnp && info.BatteryPercent.Value >= 98 ? 60 : (isXboxPnp ? 90 : 95));

            readings.Add(new DeviceReading
            {
                ProviderName = "Windows PnP",
                FallbackId = fallbackId,
                ContainerId = containerId,
                BluetoothAddress = info.BluetoothAddress,
                VendorId = info.VendorId,
                ProductId = info.ProductId,
                Name = info.BestName,
                NamePriority = 20,
                DeviceType = devType,
                ConnectionType = info.IsBluetoothLE ? ConnectionType.BluetoothLE
                    : isBluetooth ? ConnectionType.BluetoothClassic
                    : ConnectionType.UsbDongle,
                BatteryPercent = info.BatteryPercent,
                BatteryStatus = info.BatteryPercent.HasValue ? BatteryStatus.Discharging : BatteryStatus.Unknown,
                BatteryConfidence = pnpConfidence,
                IsConnected = info.IsConnected
            });
        }

        return readings;
    }

    private static async Task QueryWinRtBluetoothAsync(
        string aqsSelector,
        ConnectionType connectionType,
        Dictionary<Guid, PnpContainerAggregate> pnpByContainer,
        List<DeviceReading> readings,
        HashSet<Guid> seenContainers,
        HashSet<ulong> seenMacs,
        CancellationToken cancellationToken)
    {
        try
        {
            var devices = await DeviceInformation.FindAllAsync(aqsSelector, RequestedAepProperties)
                .AsTask(cancellationToken);

            foreach (var dev in devices)
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                if (string.IsNullOrWhiteSpace(dev.Name) || DeviceClassifier.IsSystemOrAdapterName(dev.Name, dev.Id))
                    continue;

                Guid? containerId = TryGetPropertyGuid(dev.Properties, "System.Devices.Aep.ContainerId");
                bool isConnected = TryGetPropertyBool(dev.Properties, "System.Devices.Aep.IsConnected") ?? false;
                ulong? mac = ParseMacAddress(TryGetPropertyString(dev.Properties, "System.Devices.Aep.DeviceAddress"));

                PnpContainerAggregate? pnp = null;
                if (containerId.HasValue && pnpByContainer.TryGetValue(containerId.Value, out var found))
                {
                    pnp = found;
                    seenContainers.Add(containerId.Value);
                }

                mac ??= pnp?.BluetoothAddress;
                if (mac.HasValue)
                {
                    seenMacs.Add(mac.Value);
                }

                // Some Windows Classic BT devices report connected on child PnP devnode even before AEP refreshes
                if (!isConnected && pnp is { IsConnected: true })
                {
                    isConnected = true;
                }

                // Only trust PnP battery if device is currently connected!
                int? battery = isConnected ? pnp?.BatteryPercent : null;

                var devType = DeviceClassifier.Classify(
                    dev.Name,
                    pnp?.ClassOfDevice,
                    vendorId: pnp?.VendorId,
                    productId: pnp?.ProductId);

                string fallbackId = mac.HasValue
                    ? $"bt:{mac.Value:x12}"
                    : containerId.HasValue
                        ? $"btcontainer:{containerId.Value:N}"
                        : $"winrt:{dev.Id}";

                // On Windows 10/11 Bluetooth Xbox controllers, DEVPKEY_Device_BatteryLevel often freezes at 100%
                // from initial handshake. Lower confidence on Xbox 100% (60) so live BLE GATT Uncached (100),
                // Xbox HID 0x04 (94), WGI non-100 (88), or XInput Medium/Low/Empty (78) cleanly override it.
                bool isXboxBt = pnp?.VendorId == Parsers.XboxBatteryParser.MicrosoftVendorId ||
                                Parsers.XboxBatteryParser.IsXboxName(dev.Name);
                int btConfidence = !battery.HasValue
                    ? 0
                    : (isXboxBt && battery.Value >= 98 ? 60 : (isXboxBt ? 90 : 95));

                readings.Add(new DeviceReading
                {
                    ProviderName = battery.HasValue ? "Windows PnP Battery" : "Windows Bluetooth",
                    FallbackId = fallbackId,
                    ContainerId = containerId,
                    BluetoothAddress = mac,
                    VendorId = pnp?.VendorId,
                    ProductId = pnp?.ProductId,
                    Name = dev.Name.Trim(),
                    NamePriority = 30,
                    DeviceType = devType,
                    ConnectionType = connectionType,
                    BatteryPercent = battery,
                    BatteryStatus = battery.HasValue ? BatteryStatus.Discharging : BatteryStatus.Unknown,
                    BatteryConfidence = btConfidence,
                    IsConnected = isConnected
                });
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogService.Warn($"WinRT Bluetooth enumeration ({connectionType}) warning: {ex.Message}");
        }
    }

    private static Dictionary<Guid, PnpContainerAggregate> ScanPnpContainers(CancellationToken cancellationToken)
    {
        var map = new Dictionary<Guid, PnpContainerAggregate>();

        var instanceIds = CfgMgr32Native.EnumerateDeviceInstanceIds(presentOnly: false);
        foreach (var instanceId in instanceIds)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            bool isBtNode = instanceId.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase) ||
                            instanceId.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase) ||
                            instanceId.StartsWith("BTHLEDEVICE\\", StringComparison.OrdinalIgnoreCase);

            bool isHidOrUsb = instanceId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase) ||
                              instanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase);

            if (!isBtNode && !isHidOrUsb)
                continue;

            if (!CfgMgr32Native.TryLocateDevNode(instanceId, includePhantom: isBtNode, out uint devInst))
                continue;

            var containerId = CfgMgr32Native.GetGuidProperty(devInst, CfgMgr32Native.DEVPKEY_Device_ContainerId);
            if (!containerId.HasValue)
                continue;

            byte? batteryByte = CfgMgr32Native.GetByteProperty(devInst, CfgMgr32Native.DEVPKEY_Device_BatteryLevel);
            if (!isBtNode && !batteryByte.HasValue)
                continue;

            if (!map.TryGetValue(containerId.Value, out var agg))
            {
                agg = new PnpContainerAggregate();
                map[containerId.Value] = agg;
            }

            if (isBtNode)
            {
                agg.IsBluetooth = true;
                if (instanceId.StartsWith("BTHLE", StringComparison.OrdinalIgnoreCase))
                    agg.IsBluetoothLE = true;
            }

            if (instanceId.StartsWith("ACPI\\", StringComparison.OrdinalIgnoreCase))
                agg.IsSystemInternalBattery = true;

            bool isPresent = CfgMgr32Native.GetBoolProperty(devInst, CfgMgr32Native.DEVPKEY_Device_IsPresent) ?? false;
            bool isConnectedProp = CfgMgr32Native.GetBoolProperty(devInst, CfgMgr32Native.DEVPKEY_Device_IsConnected) ?? false;
            bool isStarted = isPresent && CfgMgr32Native.IsDevNodeStarted(devInst);

            // Trust DEVPKEY_Device_IsConnected accurately; child Bluetooth service nodes can stay DN_STARTED while disconnected.
            if (isConnectedProp)
            {
                agg.IsConnected = true;
            }
            else if (!isBtNode && isStarted && batteryByte.HasValue)
            {
                agg.IsConnected = true;
            }

            if (batteryByte.HasValue && batteryByte.Value <= 100 && (isPresent || isConnectedProp))
            {
                agg.BatteryPercent = batteryByte.Value;
            }

            // Extract Bluetooth MAC
            if (!agg.BluetoothAddress.HasValue)
            {
                var macStr = CfgMgr32Native.GetStringProperty(devInst, CfgMgr32Native.DEVPKEY_Bluetooth_DeviceAddress);
                agg.BluetoothAddress = ParseMacAddress(macStr);
                if (!agg.BluetoothAddress.HasValue)
                {
                    var match = MacFromInstanceRegex.Match(instanceId);
                    if (match.Success)
                        agg.BluetoothAddress = ParseMacAddress(match.Groups["mac"].Value);
                }
            }

            // Extract Class of Device
            if (!agg.ClassOfDevice.HasValue)
            {
                var cod = CfgMgr32Native.GetUInt32Property(devInst, CfgMgr32Native.DEVPKEY_Bluetooth_ClassOfDevice);
                if (cod.HasValue && cod.Value != 0)
                    agg.ClassOfDevice = cod.Value;
            }

            // Extract VID/PID from InstanceId or HardwareIds
            if (!agg.VendorId.HasValue)
            {
                TryExtractVidPid(instanceId, out var vid, out var pid);
                if (!vid.HasValue)
                {
                    foreach (var hw in CfgMgr32Native.GetStringListProperty(devInst, CfgMgr32Native.DEVPKEY_Device_HardwareIds))
                    {
                        if (TryExtractVidPid(hw, out vid, out pid))
                            break;
                    }
                }
                agg.VendorId = vid;
                agg.ProductId = pid;
            }

            // Collect best friendly name (prefer root BTHENUM\DEV_ or BTHLE\Dev_ FriendlyName)
            var friendly = CfgMgr32Native.GetStringProperty(devInst, CfgMgr32Native.DEVPKEY_Device_FriendlyName);
            if (!string.IsNullOrWhiteSpace(friendly) && !DeviceClassifier.IsSystemOrAdapterName(friendly, instanceId))
            {
                bool isRootBtNode = instanceId.StartsWith(@"BTHENUM\DEV_", StringComparison.OrdinalIgnoreCase) ||
                                    instanceId.StartsWith(@"BTHLE\DEV_", StringComparison.OrdinalIgnoreCase);

                if (isRootBtNode || string.IsNullOrWhiteSpace(agg.BestName))
                {
                    agg.BestName = friendly;
                    agg.PrimaryInstanceId = instanceId;
                }
            }
        }

        return map;
    }

    private static bool TryExtractVidPid(string text, out ushort? vid, out ushort? pid)
    {
        var m = VidPidRegex.Match(text);
        if (m.Success &&
            ushort.TryParse(m.Groups["vid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort v) &&
            ushort.TryParse(m.Groups["pid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort p))
        {
            vid = v;
            pid = p;
            return true;
        }

        vid = null;
        pid = null;
        return false;
    }

    private static ulong? ParseMacAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var hex = value.Replace(":", "").Replace("-", "").Trim();
        if (hex.Length == 12 && ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong mac) && mac != 0)
            return mac;

        return null;
    }

    private static Guid? TryGetPropertyGuid(IReadOnlyDictionary<string, object> props, string key)
    {
        if (props.TryGetValue(key, out var val) && val is Guid g && g != Guid.Empty)
            return g;
        return null;
    }

    private static bool? TryGetPropertyBool(IReadOnlyDictionary<string, object> props, string key)
    {
        if (props.TryGetValue(key, out var val) && val is bool b)
            return b;
        return null;
    }

    private static string? TryGetPropertyString(IReadOnlyDictionary<string, object> props, string key)
    {
        if (props.TryGetValue(key, out var val) && val is string s && !string.IsNullOrWhiteSpace(s))
            return s;
        return null;
    }

    public void Dispose()
    {
    }

    private sealed class PnpContainerAggregate
    {
        public string? BestName { get; set; }
        public string? PrimaryInstanceId { get; set; }
        public bool IsBluetooth { get; set; }
        public bool IsBluetoothLE { get; set; }
        public bool IsSystemInternalBattery { get; set; }
        public bool IsConnected { get; set; }
        public int? BatteryPercent { get; set; }
        public ulong? BluetoothAddress { get; set; }
        public uint? ClassOfDevice { get; set; }
        public ushort? VendorId { get; set; }
        public ushort? ProductId { get; set; }
    }
}
