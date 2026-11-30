namespace WirelessBatteryMonitor.Models;

public enum ConnectionType
{
    Unknown = 0,
    BluetoothClassic = 1,
    BluetoothLE = 2,
    UsbDongle = 3,
    WiredUsb = 4,
    XboxWireless = 5
}

public static class ConnectionTypeExtensions
{
    public static string ToRussianLabel(this ConnectionType connection) => connection switch
    {
        ConnectionType.BluetoothClassic => "Bluetooth",
        ConnectionType.BluetoothLE => "Bluetooth LE",
        ConnectionType.UsbDongle => "USB-адаптер",
        ConnectionType.WiredUsb => "USB-кабель",
        ConnectionType.XboxWireless => "Xbox Wireless",
        _ => "Беспроводное"
    };
}
