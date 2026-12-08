using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Providers;

/// <summary>
/// Queries connected Bluetooth LE devices directly via Windows GATT Battery Service (UUID 0x180F,
/// Battery Level Characteristic 0x2A19) for exact 0–100% battery readings.
/// </summary>
internal sealed class GattBatteryProvider : IDeviceProvider
{
    private static readonly Guid BatteryServiceUuid = GattServiceUuids.Battery;
    private static readonly Guid BatteryLevelCharUuid = GattCharacteristicUuids.BatteryLevel;

    private static readonly string[] RequestedProps =
    [
        "System.Devices.Aep.IsConnected",
        "System.Devices.Aep.ContainerId"
    ];

    public string Name => "Bluetooth GATT Battery Service";

    public async Task<IReadOnlyList<DeviceReading>> PollAsync(CancellationToken cancellationToken)
    {
        var readings = new List<DeviceReading>();

        DeviceInformationCollection bleDevices;
        try
        {
            var selector = BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
            bleDevices = await DeviceInformation.FindAllAsync(selector, RequestedProps).AsTask(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogService.Warn($"GATT BLE enumeration warning: {ex.Message}");
            return readings;
        }

        foreach (var devInfo in bleDevices)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));

                using var bleDevice = await BluetoothLEDevice.FromIdAsync(devInfo.Id).AsTask(timeoutCts.Token);
                if (bleDevice is null || bleDevice.ConnectionStatus != BluetoothConnectionStatus.Connected)
                    continue;

                var servicesResult = await bleDevice
                    .GetGattServicesForUuidAsync(BatteryServiceUuid, BluetoothCacheMode.Cached)
                    .AsTask(timeoutCts.Token);

                if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
                {
                    servicesResult = await bleDevice
                        .GetGattServicesForUuidAsync(BatteryServiceUuid, BluetoothCacheMode.Uncached)
                        .AsTask(timeoutCts.Token);
                }

                if (servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
                    continue;

                int? batteryLevel = null;
                bool readLiveUncached = false;
                foreach (var service in servicesResult.Services)
                {
                    using (service)
                    {
                        var charsResult = await service
                            .GetCharacteristicsForUuidAsync(BatteryLevelCharUuid, BluetoothCacheMode.Cached)
                            .AsTask(timeoutCts.Token);

                        if (charsResult.Status != GattCommunicationStatus.Success || charsResult.Characteristics.Count == 0)
                        {
                            charsResult = await service
                                .GetCharacteristicsForUuidAsync(BatteryLevelCharUuid, BluetoothCacheMode.Uncached)
                                .AsTask(timeoutCts.Token);
                        }

                        if (charsResult.Status != GattCommunicationStatus.Success || charsResult.Characteristics.Count == 0)
                            continue;

                        var batteryChar = charsResult.Characteristics[0];
                        // Prefer live Uncached ATT radio read (bypasses Windows frozen BLE cache on Xbox Series X|S etc.)
                        var readResult = await batteryChar
                            .ReadValueAsync(BluetoothCacheMode.Uncached)
                            .AsTask(timeoutCts.Token);

                        if (readResult.Status == GattCommunicationStatus.Success && readResult.Value is { Length: >= 1 })
                        {
                            using var reader = DataReader.FromBuffer(readResult.Value);
                            byte level = reader.ReadByte();
                            if (level <= 100)
                            {
                                batteryLevel = level;
                                readLiveUncached = true;
                                break;
                            }
                        }

                        // Fallback to OS-cached GATT value if Uncached was denied/unreachable by Windows HOGP driver
                        var cachedResult = await batteryChar
                            .ReadValueAsync(BluetoothCacheMode.Cached)
                            .AsTask(timeoutCts.Token);

                        if (cachedResult.Status == GattCommunicationStatus.Success && cachedResult.Value is { Length: >= 1 })
                        {
                            using var reader = DataReader.FromBuffer(cachedResult.Value);
                            byte level = reader.ReadByte();
                            if (level <= 100)
                            {
                                batteryLevel = level;
                                readLiveUncached = false;
                                break;
                            }
                        }
                    }
                }

                if (batteryLevel.HasValue)
                {
                    Guid? containerId = devInfo.Properties.TryGetValue("System.Devices.Aep.ContainerId", out var cid) && cid is Guid g && g != Guid.Empty
                        ? g
                        : null;

                    ulong? mac = bleDevice.BluetoothAddress != 0 ? bleDevice.BluetoothAddress : null;
                    string name = !string.IsNullOrWhiteSpace(bleDevice.Name) ? bleDevice.Name : devInfo.Name;
                    bool isXbox = Parsers.XboxBatteryParser.IsXboxName(name);

                    // Live uncached BLE read always gets 100 confidence; OS-cached 100% on Xbox gets lower confidence (55)
                    // so a real non-100% reading from HID 0x04 or XInput can override a stuck Windows cache.
                    int confidence = readLiveUncached
                        ? 100
                        : (isXbox && batteryLevel.Value >= 98 ? 55 : 75);

                    readings.Add(new DeviceReading
                    {
                        ProviderName = readLiveUncached ? "GATT Battery (0x180F)" : "GATT Battery (Cached)",
                        FallbackId = mac.HasValue ? $"bt:{mac.Value:x12}" : $"gatt:{devInfo.Id}",
                        ContainerId = containerId,
                        BluetoothAddress = mac,
                        Name = name,
                        NamePriority = 35,
                        DeviceType = DeviceClassifier.Classify(name),
                        ConnectionType = ConnectionType.BluetoothLE,
                        BatteryPercent = batteryLevel.Value,
                        BatteryStatus = BatteryStatus.Discharging,
                        BatteryConfidence = confidence,
                        IsConnected = true
                    });
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Individual BLE device timed out; continue scanning other devices.
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogService.Warn($"GATT battery read failed for {devInfo.Name}: {ex.Message}");
            }
        }

        return readings;
    }

    public void Dispose()
    {
    }
}
