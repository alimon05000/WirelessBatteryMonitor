using System.Runtime.InteropServices;

namespace WirelessBatteryMonitor.Native;

/// <summary>
/// Win32 P/Invoke for real Windows pointer/keyboard settings (SystemParametersInfo)
/// and ultra-lightweight low-level keyboard/mouse remapping hooks (SetWindowsHookEx + SendInput).
/// </summary>
internal static class InputControlNative
{
    public const uint SPI_GETMOUSE = 0x0003;
    public const uint SPI_SETMOUSE = 0x0004;
    public const uint SPI_GETKEYBOARDSPEED = 0x000A;
    public const uint SPI_SETKEYBOARDSPEED = 0x000B;
    public const uint SPI_GETKEYBOARDDELAY = 0x0016;
    public const uint SPI_SETKEYBOARDDELAY = 0x0017;
    public const uint SPI_SETMOUSEBUTTONSWAP = 0x0021;
    public const uint SPI_GETWHEELSCROLLLINES = 0x0068;
    public const uint SPI_SETWHEELSCROLLLINES = 0x0069;
    public const uint SPI_GETWHEELSCROLLCHARS = 0x006C;
    public const uint SPI_SETWHEELSCROLLCHARS = 0x006D;
    public const uint SPI_GETMOUSESPEED = 0x0070;
    public const uint SPI_SETMOUSESPEED = 0x0071;
    public const uint SPI_SETMOUSETRAILS = 0x005D;
    public const uint SPI_GETMOUSETRAILS = 0x005E;
    public const uint SPI_GETSNAPTODEFBUTTON = 0x005F;
    public const uint SPI_SETSNAPTODEFBUTTON = 0x0060;
    public const uint SPI_GETMOUSEHOVERTIME = 0x0066;
    public const uint SPI_SETMOUSEHOVERTIME = 0x0067;
    public const uint SPI_GETMOUSESONAR = 0x101C;
    public const uint SPI_SETMOUSESONAR = 0x101D;
    public const uint SPI_GETMOUSECLICKLOCK = 0x101E;
    public const uint SPI_SETMOUSECLICKLOCK = 0x101F;
    public const uint SPI_GETMOUSEVANISH = 0x1020;
    public const uint SPI_SETMOUSEVANISH = 0x1021;
    public const uint SPI_GETMOUSEWHEELROUTING = 0x201C;
    public const uint SPI_SETMOUSEWHEELROUTING = 0x201D;
    public const int MOUSEWHEEL_ROUTING_FOCUS = 0;
    public const int MOUSEWHEEL_ROUTING_HYBRID = 1;
    public const int MOUSEWHEEL_ROUTING_MOUSE_POS = 2;

    public const uint SPIF_UPDATEINIFILE = 0x01;
    public const uint SPIF_SENDCHANGE = 0x02;

    public const int SM_SWAPBUTTON = 23;

    public const int WH_KEYBOARD_LL = 13;
    public const int WH_MOUSE_LL = 14;

    public const int WM_KEYDOWN = 0x0100;
    public const int WM_KEYUP = 0x0101;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_SYSKEYUP = 0x0105;

    public const int WM_MBUTTONDOWN = 0x0207;
    public const int WM_MBUTTONUP = 0x0208;
    public const int WM_XBUTTONDOWN = 0x020B;
    public const int WM_XBUTTONUP = 0x020C;

    public const uint LLKHF_INJECTED = 0x10;
    public const uint LLMHF_INJECTED = 0x01;

    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    public const uint KEYEVENTF_KEYUP = 0x0002;

    /// <summary>
    /// Signature written into dwExtraInfo so our own SendInput injections are never re-intercepted.
    /// </summary>
    public static readonly UIntPtr InjectedMagic = new(0x57424D31);

    public delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref int pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    public static extern uint GetDoubleClickTime();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetDoubleClickTime(uint uInterval);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref bool pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    public static void SendKeyEvent(ushort vk, bool keyUp)
    {
        uint flags = keyUp ? KEYEVENTF_KEYUP : 0;
        if (IsExtendedKey(vk))
            flags |= KEYEVENTF_EXTENDEDKEY;

        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = InjectedMagic
                }
            }
        };

        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    public static void SendKeyTap(ushort vk)
    {
        SendKeyEvent(vk, keyUp: false);
        SendKeyEvent(vk, keyUp: true);
    }

    public static void SendCtrlCombo(ushort vk)
    {
        const ushort VK_CONTROL = 0x11;
        SendKeyEvent(VK_CONTROL, keyUp: false);
        SendKeyEvent(vk, keyUp: false);
        SendKeyEvent(vk, keyUp: true);
        SendKeyEvent(VK_CONTROL, keyUp: true);
    }

    private static bool IsExtendedKey(ushort vk) => vk is
        0x21 or 0x22 or 0x23 or 0x24 or // PageUp, PageDown, End, Home
        0x25 or 0x26 or 0x27 or 0x28 or // Arrows
        0x2D or 0x2E or                 // Insert, Delete
        0x5B or 0x5C or 0x5D or         // LWin, RWin, Apps
        0xA3 or 0xA5 or                 // RCtrl, RAlt
        0xAD or 0xAE or 0xAF or 0xB0 or 0xB1 or 0xB3; // Media keys
}
