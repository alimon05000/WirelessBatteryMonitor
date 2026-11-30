using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.DeviceControl;

public sealed record KeyOption(int VirtualKey, string Label)
{
    public override string ToString() => Label;
}

public sealed record ActionOption(RemapActionKind Kind, string Label)
{
    public override string ToString() => Label;
}

public static class VirtualKeyCatalog
{
    public static readonly IReadOnlyList<KeyOption> CommonKeys = BuildKeys();

    public static readonly IReadOnlyList<ActionOption> RemapActions =
    [
        new(RemapActionKind.Key, "Нажать клавишу"),
        new(RemapActionKind.VolumeUp, "Громкость +"),
        new(RemapActionKind.VolumeDown, "Громкость −"),
        new(RemapActionKind.VolumeMute, "Отключить звук"),
        new(RemapActionKind.PlayPause, "Воспроизведение / Пауза"),
        new(RemapActionKind.NextTrack, "Следующий трек"),
        new(RemapActionKind.PrevTrack, "Предыдущий трек"),
        new(RemapActionKind.Copy, "Копировать (Ctrl+C)"),
        new(RemapActionKind.Paste, "Вставить (Ctrl+V)"),
        new(RemapActionKind.Disable, "Отключить клавишу")
    ];

    private static readonly Dictionary<int, string> KeyNameMap = CommonKeys
        .GroupBy(k => k.VirtualKey)
        .ToDictionary(g => g.Key, g => g.First().Label);

    public static string GetKeyName(int vk)
    {
        if (KeyNameMap.TryGetValue(vk, out var label))
            return label;
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        return $"VK 0x{vk:X2}";
    }

    public static string GetActionDescription(RemapActionKind kind, int targetVk) => kind switch
    {
        RemapActionKind.Key => GetKeyName(targetVk),
        RemapActionKind.Disable => "Отключена",
        RemapActionKind.VolumeUp => "Громкость +",
        RemapActionKind.VolumeDown => "Громкость −",
        RemapActionKind.VolumeMute => "Без звука",
        RemapActionKind.PlayPause => "Пауза / Воспр.",
        RemapActionKind.NextTrack => "След. трек",
        RemapActionKind.PrevTrack => "Пред. трек",
        RemapActionKind.Copy => "Ctrl + C",
        RemapActionKind.Paste => "Ctrl + V",
        _ => GetKeyName(targetVk)
    };

    public static string GetMouseButtonLabel(MouseRemapSource src) => src switch
    {
        MouseRemapSource.XButton1 => "Боковая кнопка 1 (Назад)",
        MouseRemapSource.XButton2 => "Боковая кнопка 2 (Вперёд)",
        MouseRemapSource.MiddleButton => "Нажатие колеса (Средняя)",
        _ => src.ToString()
    };

    private static List<KeyOption> BuildKeys()
    {
        var list = new List<KeyOption>
        {
            new(0x14, "Caps Lock"),
            new(0x1B, "Esc"),
            new(0x09, "Tab"),
            new(0x20, "Space (Пробел)"),
            new(0x0D, "Enter"),
            new(0x08, "Backspace"),
            new(0x2D, "Insert"),
            new(0x2E, "Delete"),
            new(0x24, "Home"),
            new(0x23, "End"),
            new(0x21, "Page Up"),
            new(0x22, "Page Down"),
            new(0x91, "Scroll Lock"),
            new(0x13, "Pause"),
            new(0x2C, "Print Screen"),
            new(0x5D, "Menu (Apps)"),
            new(0xA0, "Left Shift"),
            new(0xA1, "Right Shift"),
            new(0xA2, "Left Ctrl"),
            new(0xA3, "Right Ctrl"),
            new(0xA4, "Left Alt"),
            new(0xA5, "Right Alt"),
            new(0x5B, "Left Win"),
            new(0x5C, "Right Win"),
            new(0xC0, "` / ~ (Ё)"),
            new(0x26, "Стрелка вверх"),
            new(0x28, "Стрелка вниз"),
            new(0x25, "Стрелка влево"),
            new(0x27, "Стрелка вправо"),
        };

        for (int f = 1; f <= 12; f++)
            list.Add(new KeyOption(0x6F + f, $"F{f}"));

        for (char c = 'A'; c <= 'Z'; c++)
            list.Add(new KeyOption(c, c.ToString()));

        for (char d = '0'; d <= '9'; d++)
            list.Add(new KeyOption(d, d.ToString()));

        for (int n = 0; n <= 9; n++)
            list.Add(new KeyOption(0x60 + n, $"Num {n}"));

        return list;
    }
}
