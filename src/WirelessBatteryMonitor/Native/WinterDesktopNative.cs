using System.Runtime.InteropServices;
using System.Text;
using WirelessBatteryMonitor.Services.Winter;

namespace WirelessBatteryMonitor.Native;

/// <summary>
/// Lightweight Win32 helpers for the Winter Desktop overlay &amp; non-destructive Live Wallpaper:
/// - Click-through WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW overlay flags
/// - Passive GetCursorPos (ZERO mouse hooks!)
/// - Visible Z-ordered desktop window top-edge scanner via EnumWindows + DwmGetWindowAttribute
/// - Non-destructive Desktop WorkerW / HWND_BOTTOM attachment for live winter wallpaper scenes
/// </summary>
internal static class WinterDesktopNative
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;

    private const uint SMTO_NORMAL = 0x0000;
    private static readonly IntPtr HWND_BOTTOM = new(1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    /// <summary>
    /// Makes a WPF overlay 100% click-through, non-activating, and hidden from Alt+Tab.
    /// Does NOT forcibly inject WS_EX_LAYERED (WPF manages WS_EX_LAYERED itself when AllowsTransparency="True";
    /// injecting WS_EX_LAYERED onto an opaque window would render it invisible!).
    /// </summary>
    public static void MakeClickThroughOverlay(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    /// <summary>
    /// Places a live winter wallpaper window cleanly behind desktop icons &amp; windows without touching real Windows wallpaper.
    /// Supports both Windows 10/11 22H2–23H2 (sibling WorkerW) and Windows 11 24H2+ (WorkerW child inside Progman),
    /// with a safe HWND_BOTTOM fallback if Explorer's desktop hierarchy differs.
    /// </summary>
    public static bool AttachToDesktopWallpaperLayer(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        MakeClickThroughOverlay(hwnd);

        try
        {
            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
            {
                // Standard Windows 10/11 message asking Progman to spawn the WorkerW wallpaper layer
                SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), SMTO_NORMAL, 800, out _);

                IntPtr workerW = IntPtr.Zero;

                // Path A: Windows 10 & Windows 11 22H2/23H2 — WorkerW sibling immediately after the window holding SHELLDLL_DefView
                EnumWindows((top, _) =>
                {
                    IntPtr shellDefView = FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (shellDefView != IntPtr.Zero)
                    {
                        workerW = FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
                    }
                    return true;
                }, IntPtr.Zero);

                // Path B: Windows 11 24H2+ — WorkerW sits directly as a child of Progman behind SHELLDLL_DefView
                if (workerW == IntPtr.Zero)
                {
                    workerW = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
                }

                if (workerW != IntPtr.Zero)
                {
                    SetParent(hwnd, workerW);
                    AlignWallpaperToPrimaryMonitor(hwnd);
                    return true;
                }
            }
        }
        catch
        {
            // Fall through cleanly to HWND_BOTTOM desktop-anchored mode
        }

        SendToDesktopBottom(hwnd);
        return false;
    }

    /// <summary>
    /// Positions a WorkerW-parented wallpaper window squarely onto the primary monitor
    /// even on multi-monitor layouts where secondary displays sit at negative X/Y coordinates.
    /// </summary>
    public static void AlignWallpaperToPrimaryMonitor(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        IntPtr parent = GetParent(hwnd);
        int primaryW = GetSystemMetrics(SM_CXSCREEN);
        int primaryH = GetSystemMetrics(SM_CYSCREEN);
        if (primaryW <= 0 || primaryH <= 0) return;

        int relX = 0;
        int relY = 0;
        if (parent != IntPtr.Zero && GetWindowRect(parent, out RECT pr))
        {
            relX = -pr.Left;
            relY = -pr.Top;
        }

        SetWindowPos(hwnd, IntPtr.Zero, relX, relY, primaryW, primaryH, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    public static void DetachFromDesktopWallpaperLayer(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try { SetParent(hwnd, IntPtr.Zero); } catch { }
    }

    public static void SendToDesktopBottom(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>
    /// Enumerates visible, non-minimized, non-cloaked top-level desktop windows in Z-order (topmost first),
    /// converted cleanly into WPF DIPs for snow accumulation &amp; garland placement.
    /// </summary>
    public static List<DesktopWindowRect> EnumerateVisibleWindowRects(
        double dpiScale,
        double screenWidthDip,
        double screenHeightDip,
        IntPtr overlayHwnd,
        IntPtr wallpaperHwnd)
    {
        var result = new List<DesktopWindowRect>(16);
        var sb = new StringBuilder(128);
        double invScale = dpiScale > 0.1 ? 1.0 / dpiScale : 1.0;

        EnumWindows((hwnd, _) =>
        {
            if (hwnd == overlayHwnd || hwnd == wallpaperHwnd)
                return true;

            if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
                return true;

            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((ex & WS_EX_TOOLWINDOW) != 0)
                return true;

            // Skip UWP suspended/cloaked windows (Windows 10/11 hidden virtual desktop or background Store apps)
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            sb.Clear();
            GetClassName(hwnd, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
                or "Windows.UI.Core.CoreWindow" or "ApplicationFrameInputSinkWindow"
                or "EdgeUiInputTopWndClass" or "DV2ControlHost")
            {
                return true;
            }

            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, Marshal.SizeOf<RECT>()) != 0)
            {
                if (!GetWindowRect(hwnd, out r))
                    return true;
            }

            double left = r.Left * invScale;
            double top = r.Top * invScale;
            double right = r.Right * invScale;
            double bottom = r.Bottom * invScale;
            double w = right - left;
            double h = bottom - top;

            if (w < 140 || h < 80)
                return true;

            // Skip fully off-screen or fullscreen windows (maximized windows near top=0 leave no room for top snow)
            if (right <= 0 || left >= screenWidthDip || bottom <= 0 || top >= screenHeightDip)
                return true;

            if (w >= screenWidthDip - 8 && h >= screenHeightDip - 8)
                return true;

            result.Add(new DesktopWindowRect(hwnd.ToInt64(), left, top, right, bottom));
            return result.Count < 14;
        }, IntPtr.Zero);

        return result;
    }
}
