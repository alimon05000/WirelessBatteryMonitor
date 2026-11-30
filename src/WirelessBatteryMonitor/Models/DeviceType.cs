namespace WirelessBatteryMonitor.Models;

public enum DeviceType
{
    Other = 0,
    Gamepad = 1,
    Keyboard = 2,
    Mouse = 3,
    Headphones = 4,
    Earbuds = 5,
    Speaker = 6,
    Stylus = 7
}

public static class DeviceTypeExtensions
{
    public static string ToRussianLabel(this DeviceType type) => type switch
    {
        DeviceType.Gamepad => "Геймпад",
        DeviceType.Keyboard => "Клавиатура",
        DeviceType.Mouse => "Мышь",
        DeviceType.Headphones => "Наушники",
        DeviceType.Earbuds => "Вкладыши",
        DeviceType.Speaker => "Колонка",
        DeviceType.Stylus => "Стилус",
        _ => "Беспроводное устройство"
    };

    /// <summary>
    /// Segoe MDL2 Assets / Segoe Fluent Icons glyph (guaranteed on Windows 10 &amp; 11).
    /// </summary>
    public static string ToFluentGlyph(this DeviceType type) => type switch
    {
        DeviceType.Gamepad => "\uE7FC",     // Game
        DeviceType.Keyboard => "\uE765",    // KeyboardClassic
        DeviceType.Mouse => "\uE962",       // Mouse
        DeviceType.Headphones => "\uE7F6",  // Headphone
        DeviceType.Earbuds => "\uE7F6",     // Headphone
        DeviceType.Speaker => "\uE7F5",     // Speakers
        DeviceType.Stylus => "\uED63",      // PenWorkspace
        _ => "\uE702"                       // Bluetooth
    };

    /// <summary>
    /// Compact Unicode symbol for tooltips and toast notifications.
    /// </summary>
    public static string ToEmoji(this DeviceType type) => type switch
    {
        DeviceType.Gamepad => "🎮",
        DeviceType.Keyboard => "⌨️",
        DeviceType.Mouse => "🖱️",
        DeviceType.Headphones => "🎧",
        DeviceType.Earbuds => "🎧",
        DeviceType.Speaker => "🔊",
        DeviceType.Stylus => "✏️",
        _ => "📶"
    };
}
