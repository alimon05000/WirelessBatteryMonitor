using WirelessBatteryMonitor.Localization;
namespace WirelessBatteryMonitor.Models;

public enum ConnectionType
{
    Unknown = 0,
    BluetoothClassic = 1,
    BluetoothLE = 2,
    UsbDongle = 3,
    WiredUsb = 4,
    XboxWireless = 5,
    Radio24Ghz = 6
}

public static class ConnectionTypeExtensions
{
    public static string ToRussianLabel(this ConnectionType connection) => connection switch
    {
        ConnectionType.BluetoothClassic => "Bluetooth",
        ConnectionType.BluetoothLE => "Bluetooth LE",
        ConnectionType.UsbDongle => UiText.Get("Радиоканал 2.4 ГГц"),
        ConnectionType.Radio24Ghz => UiText.Get("Радиоканал 2.4 ГГц"),
        ConnectionType.WiredUsb => UiText.Get("USB-кабель"),
        ConnectionType.XboxWireless => "Xbox Wireless",
        _ => UiText.Get("Беспроводное")
    };
}
