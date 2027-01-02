using WirelessBatteryMonitor.Localization;
using System.Windows.Input;

namespace WirelessBatteryMonitor.Models;

/// <summary>
/// User-configurable global keyboard shortcut (any modifier combination + any key, or disabled when VirtualKey == 0).
/// </summary>
public sealed class HotkeyBinding
{
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    public int VirtualKey { get; set; }
    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public bool Shift { get; set; }
    public bool Win { get; set; }

    public bool IsEmpty => VirtualKey <= 0;

    public uint Win32Modifiers =>
        (Ctrl ? MOD_CONTROL : 0u) |
        (Alt ? MOD_ALT : 0u) |
        (Shift ? MOD_SHIFT : 0u) |
        (Win ? MOD_WIN : 0u) |
        MOD_NOREPEAT;

    public string DisplayText
    {
        get
        {
            if (IsEmpty)
                return UiText.Get("Не назначено");

            var parts = new List<string>(5);
            if (Ctrl) parts.Add("Ctrl");
            if (Alt) parts.Add("Alt");
            if (Shift) parts.Add("Shift");
            if (Win) parts.Add("Win");
            parts.Add(FormatVirtualKey(VirtualKey));
            return string.Join(" + ", parts);
        }
    }

    public HotkeyBinding Clone() => new()
    {
        VirtualKey = VirtualKey,
        Ctrl = Ctrl,
        Alt = Alt,
        Shift = Shift,
        Win = Win
    };

    public bool SameAs(HotkeyBinding? other) =>
        other is not null &&
        VirtualKey == other.VirtualKey &&
        Ctrl == other.Ctrl &&
        Alt == other.Alt &&
        Shift == other.Shift &&
        Win == other.Win;

    public static bool IsPureModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System or Key.None;

    public static HotkeyBinding? TryFromWpfKey(Key key, ModifierKeys modifiers)
    {
        if (IsPureModifierKey(key))
            return null;

        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0)
            return null;

        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        bool win = (modifiers & ModifierKeys.Windows) != 0;

        // Require at least one modifier for regular typing keys (A-Z, 0-9, Space, OEM),
        // while allowing standalone Function/Special keys (F1..F24, Insert, Pause, Scroll, PrintScreen, NumPad).
        bool isFunctionOrSpecial = (vk >= 0x70 && vk <= 0x87) || vk is 0x13 or 0x2C or 0x2D or 0x91;
        if (!ctrl && !alt && !shift && !win && !isFunctionOrSpecial)
            return null;

        return new HotkeyBinding
        {
            VirtualKey = vk,
            Ctrl = ctrl,
            Alt = alt,
            Shift = shift,
            Win = win
        };
    }

    public static string FormatVirtualKey(int vk)
    {
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x6F}";
        if (vk is >= 0x60 and <= 0x69) return $"Num{vk - 0x60}";

        return vk switch
        {
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x13 => "Pause",
            0x20 => "Space",
            0x21 => "PgUp",
            0x22 => "PgDn",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2C => "PrtSc",
            0x2D => "Insert",
            0x2E => "Delete",
            0x6A => "Num*",
            0x6B => "Num+",
            0x6D => "Num-",
            0x6E => "Num.",
            0x6F => "Num/",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => KeyInterop.KeyFromVirtualKey(vk).ToString()
        };
    }

    public override string ToString() => DisplayText;
}
