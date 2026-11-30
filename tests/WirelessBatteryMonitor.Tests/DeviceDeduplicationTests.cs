using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public class DeviceDeduplicationTests
{
    [Fact]
    public void Merge_BluetoothAndHidDualShock4_DeduplicatesByContainerId()
    {
        var container = Guid.NewGuid();
        ulong mac = 0x7020846E48EC;

        var readings = new[]
        {
            new DeviceReading
            {
                ProviderName = "Windows Bluetooth",
                FallbackId = $"bt:{mac:x12}",
                ContainerId = container,
                BluetoothAddress = mac,
                Name = "Wireless Controller",
                NamePriority = 30,
                DeviceType = DeviceType.Gamepad,
                ConnectionType = ConnectionType.BluetoothClassic,
                BatteryPercent = null,
                BatteryConfidence = 0,
                IsConnected = true
            },
            new DeviceReading
            {
                ProviderName = "DualShock 4 HID",
                FallbackId = $"hidcontainer:{container:N}",
                ContainerId = container,
                VendorId = 0x054C,
                ProductId = 0x09CC,
                Name = "DualShock 4",
                NamePriority = 80,
                DeviceType = DeviceType.Gamepad,
                ConnectionType = ConnectionType.BluetoothClassic,
                BatteryPercent = 85,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 100,
                IsConnected = true
            }
        };

        var merged = DeviceMerger.Merge(readings);

        Assert.Single(merged);
        Assert.Equal("bt:7020846e48ec", merged[0].Id);
        Assert.Equal("DualShock 4", merged[0].Name);
        Assert.Equal(85, merged[0].BatteryPercent);
        Assert.True(merged[0].IsConnected);
    }

    [Fact]
    public void Merge_LogitechMultiSlotReceiver_DoesNotCollapseDistinctSlots()
    {
        var receiverContainer = Guid.NewGuid();
        var readings = new[]
        {
            new DeviceReading
            {
                ProviderName = "Logitech HID++ 2.0",
                FallbackId = "logitech:rc1:slot1",
                ContainerId = receiverContainer,
                Name = "G305 LIGHTSPEED",
                NamePriority = 95,
                DeviceType = DeviceType.Mouse,
                ConnectionType = ConnectionType.UsbDongle,
                BatteryPercent = 72,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 95,
                IsConnected = true,
                IsMultiSlotReceiverChild = true
            },
            new DeviceReading
            {
                ProviderName = "Logitech HID++ 2.0",
                FallbackId = "logitech:rc1:slot2",
                ContainerId = receiverContainer,
                Name = "MX Keys",
                NamePriority = 95,
                DeviceType = DeviceType.Keyboard,
                ConnectionType = ConnectionType.UsbDongle,
                BatteryPercent = 90,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 95,
                IsConnected = true,
                IsMultiSlotReceiverChild = true
            }
        };

        var merged = DeviceMerger.Merge(readings);

        Assert.Equal(2, merged.Count);
        Assert.Contains(merged, d => d.Name == "G305 LIGHTSPEED" && d.BatteryPercent == 72);
        Assert.Contains(merged, d => d.Name == "MX Keys" && d.BatteryPercent == 90);
    }

    [Fact]
    public void Merge_XboxBluetoothAndXInput_PrefersHigherConfidenceExactPercent()
    {
        var readings = new[]
        {
            new DeviceReading
            {
                ProviderName = "GATT Battery (0x180F)",
                FallbackId = "bt:aabbccddeeff",
                BluetoothAddress = 0xAABBCCDDEEFF,
                VendorId = 0x045E,
                Name = "Xbox Wireless Controller",
                NamePriority = 35,
                DeviceType = DeviceType.Gamepad,
                ConnectionType = ConnectionType.BluetoothLE,
                BatteryPercent = 83,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 100,
                IsConnected = true
            },
            new DeviceReading
            {
                ProviderName = "XInput 1.4",
                FallbackId = "xinput:0",
                VendorId = 0x045E,
                Name = "Xbox Controller",
                NamePriority = 40,
                DeviceType = DeviceType.Gamepad,
                ConnectionType = ConnectionType.XboxWireless,
                BatteryPercent = 65,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 45,
                IsConnected = true
            }
        };

        var merged = DeviceMerger.Merge(readings);

        Assert.Single(merged);
        Assert.Equal(83, merged[0].BatteryPercent);
    }

    [Fact]
    public void Merge_DisconnectedDevice_NeverShowsStaleBatteryPercent()
    {
        var readings = new[]
        {
            new DeviceReading
            {
                ProviderName = "Windows Bluetooth",
                FallbackId = "bt:112233445566",
                BluetoothAddress = 0x112233445566,
                Name = "Sony WH-1000XM5",
                DeviceType = DeviceType.Headphones,
                ConnectionType = ConnectionType.BluetoothClassic,
                BatteryPercent = 40,
                BatteryConfidence = 95,
                IsConnected = false
            }
        };

        var merged = DeviceMerger.Merge(readings);

        Assert.Single(merged);
        Assert.False(merged[0].IsConnected);
        Assert.Null(merged[0].BatteryPercent);
    }
}
