using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Providers.Parsers;

namespace WirelessBatteryMonitor.Services.Providers;

/// <summary>
/// Direct Windows HID provider for PlayStation DualShock 4, PlayStation DualSense / DualSense Edge,
/// and Nintendo Switch Pro / Joy-Con controllers (both Bluetooth and USB).
/// Opens handles with shared read/write access so games and Steam/DS4Windows remain completely unaffected.
/// </summary>
internal sealed class HidControllerProvider : IDeviceProvider
{
    public string Name => "PlayStation & Nintendo HID";

    public Task<IReadOnlyList<DeviceReading>> PollAsync(CancellationToken cancellationToken)
        => Task.Run<IReadOnlyList<DeviceReading>>(() => PollSync(cancellationToken), cancellationToken);

    private static List<DeviceReading> PollSync(CancellationToken cancellationToken)
    {
        var results = new List<DeviceReading>();
        var hidDevices = HidNative.GetCachedHidDevices();

        foreach (var dev in hidDevices)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            if (PlayStationReportParser.IsDualShock4(dev.VendorId, dev.ProductId))
            {
                // Only inspect the primary gamepad collection (UsagePage 0x01, Usage 0x05)
                if (dev.UsagePage != 0x01 || (dev.Usage != 0x05 && dev.Usage != 0x04))
                    continue;

                var reading = ReadDualShock4(dev);
                if (reading is not null)
                    results.Add(reading);
            }
            else if (PlayStationReportParser.IsDualSense(dev.VendorId, dev.ProductId))
            {
                if (dev.UsagePage != 0x01 || (dev.Usage != 0x05 && dev.Usage != 0x04))
                    continue;

                var reading = ReadDualSense(dev);
                if (reading is not null)
                    results.Add(reading);
            }
            else if (SwitchReportParser.IsSwitchController(dev.VendorId, dev.ProductId))
            {
                if (dev.UsagePage != 0x01 || (dev.Usage != 0x05 && dev.Usage != 0x04))
                    continue;

                var reading = ReadSwitchController(dev);
                if (reading is not null)
                    results.Add(reading);
            }
        }

        return results;
    }

    private static DeviceReading? ReadDualShock4(HidNative.HidDeviceInfo dev)
    {
        bool isBluetooth = dev.InputReportLength >= 78 ||
                           dev.DevicePath.Contains("00001124-0000-1000-8000-00805f9b34fb", StringComparison.OrdinalIgnoreCase);

        ParsedBattery parsed = default;
        try
        {
            using var handle = HidNative.OpenHidOverlapped(dev.DevicePath, writeAccess: false);
            if (!handle.IsInvalid)
            {
                if (isBluetooth)
                {
                    // Reading Feature Report 0x02 (calibration) switches DS4 Bluetooth from 10-byte basic report 0x01
                    // into full 78-byte extended report 0x11 containing the real battery level & charging flag!
                    int featLen = Math.Max((int)dev.FeatureReportLength, 37);
                    var featBuf = new byte[featLen];
                    featBuf[0] = 0x02;
                    HidNative.HidD_GetFeature(handle, featBuf, (uint)featBuf.Length);
                }

                HidNative.HidD_FlushQueue(handle);

                int reportLen = Math.Max((int)dev.InputReportLength, isBluetooth ? 78 : 64);
                var buf = new byte[reportLen];

                for (int attempt = 0; attempt < 6; attempt++)
                {
                    int bytesRead = HidNative.ReadWithTimeout(handle, buf, timeoutMs: 250);
                    if (bytesRead <= 0)
                        break;

                    var candidate = PlayStationReportParser.ParseDualShock4(buf.AsSpan(0, bytesRead));
                    if (candidate.IsValid)
                    {
                        parsed = candidate;
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"DualShock 4 HID read warning ({dev.DevicePath}): {ex.Message}");
        }

        var connType = dev.ProductId == PlayStationReportParser.DualShock4DonglePid
            ? ConnectionType.UsbDongle
            : isBluetooth ? ConnectionType.BluetoothClassic : ConnectionType.WiredUsb;

        return new DeviceReading
        {
            ProviderName = "DualShock 4 HID",
            FallbackId = BuildHidFallbackId(dev),
            ContainerId = dev.ContainerId,
            VendorId = dev.VendorId,
            ProductId = dev.ProductId,
            SerialNumber = dev.SerialNumber,
            Name = PlayStationReportParser.GetControllerName(dev.ProductId),
            NamePriority = 80,
            DeviceType = DeviceType.Gamepad,
            ConnectionType = connType,
            BatteryPercent = parsed.IsValid ? parsed.Percent : null,
            BatteryStatus = parsed.IsValid ? parsed.Status : BatteryStatus.Unknown,
            BatteryConfidence = parsed.IsValid ? 100 : 0,
            IsConnected = true
        };
    }

    private static DeviceReading? ReadDualSense(HidNative.HidDeviceInfo dev)
    {
        bool isBluetooth = dev.InputReportLength >= 78 ||
                           dev.DevicePath.Contains("00001124-0000-1000-8000-00805f9b34fb", StringComparison.OrdinalIgnoreCase);

        ParsedBattery parsed = default;
        try
        {
            using var handle = HidNative.OpenHidOverlapped(dev.DevicePath, writeAccess: false);
            if (!handle.IsInvalid)
            {
                if (isBluetooth)
                {
                    // Reading Feature Report 0x05 (calibration) activates DualSense Bluetooth extended report 0x31
                    int featLen = Math.Max((int)dev.FeatureReportLength, 41);
                    var featBuf = new byte[featLen];
                    featBuf[0] = 0x05;
                    HidNative.HidD_GetFeature(handle, featBuf, (uint)featBuf.Length);
                }

                HidNative.HidD_FlushQueue(handle);

                int reportLen = Math.Max((int)dev.InputReportLength, isBluetooth ? 78 : 64);
                var buf = new byte[reportLen];

                for (int attempt = 0; attempt < 6; attempt++)
                {
                    int bytesRead = HidNative.ReadWithTimeout(handle, buf, timeoutMs: 250);
                    if (bytesRead <= 0)
                        break;

                    var candidate = PlayStationReportParser.ParseDualSense(buf.AsSpan(0, bytesRead));
                    if (candidate.IsValid)
                    {
                        parsed = candidate;
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"DualSense HID read warning ({dev.DevicePath}): {ex.Message}");
        }

        return new DeviceReading
        {
            ProviderName = "DualSense HID",
            FallbackId = BuildHidFallbackId(dev),
            ContainerId = dev.ContainerId,
            VendorId = dev.VendorId,
            ProductId = dev.ProductId,
            SerialNumber = dev.SerialNumber,
            Name = PlayStationReportParser.GetControllerName(dev.ProductId),
            NamePriority = 85,
            DeviceType = DeviceType.Gamepad,
            ConnectionType = isBluetooth ? ConnectionType.BluetoothClassic : ConnectionType.WiredUsb,
            BatteryPercent = parsed.IsValid ? parsed.Percent : null,
            BatteryStatus = parsed.IsValid ? parsed.Status : BatteryStatus.Unknown,
            BatteryConfidence = parsed.IsValid ? 100 : 0,
            IsConnected = true
        };
    }

    private static DeviceReading? ReadSwitchController(HidNative.HidDeviceInfo dev)
    {
        bool isBluetooth = dev.DevicePath.Contains("00001124-0000-1000-8000-00805f9b34fb", StringComparison.OrdinalIgnoreCase);
        ParsedBattery parsed = default;

        try
        {
            using var handle = HidNative.OpenHidOverlapped(dev.DevicePath, writeAccess: false);
            if (!handle.IsInvalid)
            {
                HidNative.HidD_FlushQueue(handle);
                int reportLen = Math.Max((int)dev.InputReportLength, 49);
                var buf = new byte[reportLen];

                for (int attempt = 0; attempt < 5; attempt++)
                {
                    int bytesRead = HidNative.ReadWithTimeout(handle, buf, timeoutMs: 200);
                    if (bytesRead <= 0)
                        break;

                    var candidate = SwitchReportParser.ParseReport(buf.AsSpan(0, bytesRead));
                    if (candidate.IsValid)
                    {
                        parsed = candidate;
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"Switch Controller HID read warning ({dev.DevicePath}): {ex.Message}");
        }

        return new DeviceReading
        {
            ProviderName = "Nintendo Switch HID",
            FallbackId = BuildHidFallbackId(dev),
            ContainerId = dev.ContainerId,
            VendorId = dev.VendorId,
            ProductId = dev.ProductId,
            SerialNumber = dev.SerialNumber,
            Name = SwitchReportParser.GetControllerName(dev.ProductId),
            NamePriority = 80,
            DeviceType = DeviceType.Gamepad,
            ConnectionType = isBluetooth ? ConnectionType.BluetoothClassic : ConnectionType.WiredUsb,
            BatteryPercent = parsed.IsValid ? parsed.Percent : null,
            BatteryStatus = parsed.IsValid ? parsed.Status : BatteryStatus.Unknown,
            BatteryConfidence = parsed.IsValid ? 90 : 0,
            IsConnected = true
        };
    }

    private static string BuildHidFallbackId(HidNative.HidDeviceInfo dev)
    {
        if (!string.IsNullOrWhiteSpace(dev.SerialNumber))
            return $"hid:{dev.VendorId:x4}:{dev.ProductId:x4}:{dev.SerialNumber.ToLowerInvariant()}";
        if (dev.ContainerId.HasValue)
            return $"hidcontainer:{dev.ContainerId.Value:N}";
        return $"hid:{dev.VendorId:x4}:{dev.ProductId:x4}";
    }

    public void Dispose()
    {
    }
}
