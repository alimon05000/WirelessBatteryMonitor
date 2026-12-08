using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.Winter;

namespace WirelessBatteryMonitor.Native;

internal enum WallpaperAttachMode
{
    None = 0,
    RaisedProgman = 1,
    ClassicWorkerW = 2,
    DesktopBackdrop = 3
}

internal readonly record struct WallpaperAttachResult(
    WallpaperAttachMode Mode,
    IntPtr ParentHwnd,
    IntPtr ShellDefViewHwnd,
    IntPtr WorkerWHwnd);

/// <summary>
/// Lightweight Win32 helpers for the Winter Desktop overlay &amp; non-destructive Live Wallpaper:
/// - Click-through WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW overlay toggle
/// - Passive GetCursorPos (ZERO mouse hooks!)
/// - Visible Z-ordered desktop window top-edge scanner via EnumWindows + DwmGetWindowAttribute
/// - Full Windows 11 24H2/25H2 RaisedDesktop (Progman + WS_EX_LAYERED + SetLayeredWindowAttributes + Z-order behind SHELLDLL_DefView)
///   AND Classic Windows 10/11 WorkerW support, plus HWND_BOTTOM fallback.
/// </summary>
internal static class WinterDesktopNative
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;

    private const int WS_CHILD = 0x40000000;
    private const int WS_CLIPSIBLINGS = 0x04000000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const uint GW_HWNDPREV = 3;
    private const uint GW_HWNDNEXT = 2;

    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;

    private const uint LWA_ALPHA = 0x00000002;

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;

    private const uint SMTO_NORMAL = 0x0000;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private static readonly IntPtr HWND_BOTTOM = new(1);
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;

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

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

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
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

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
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, [MarshalAs(UnmanagedType.Bool)] bool bErase);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);

    public static void ApplyOpaqueLayeredAttributes(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
    }

    /// <summary>
    /// Makes a WPF overlay 100% click-through, non-activating, and hidden from Alt+Tab.
    /// Does NOT forcibly inject WS_EX_LAYERED (WPF manages WS_EX_LAYERED itself when AllowsTransparency="True").
    /// </summary>
    public static void MakeClickThroughOverlay(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    /// <summary>
    /// Toggles click-through mode on the snow overlay:
    /// - clickThrough = true: 100% transparent to clicks (default for Варежка / Лопата, ZERO interference!)
    /// - clickThrough = false: temporarily accepts mouse drags ONLY when user activates "⛄ Снежки" sculpting mode.
    /// </summary>
    public static void SetOverlayClickThrough(IntPtr hwnd, bool clickThrough)
    {
        if (hwnd == IntPtr.Zero) return;
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        if (clickThrough)
            ex = (ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        else
            ex = (ex & ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE)) | WS_EX_TOOLWINDOW;

        SetWindowLong(hwnd, GWL_EXSTYLE, ex);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>
    /// Detects third-party live wallpaper engines (Steam Wallpaper Engine, Lively, Sucrose, DeskScapes)
    /// that own the Progman/WorkerW layer and would cover embedded Progman child windows.
    /// </summary>
    public static string? DetectThirdPartyWallpaperEngine()
    {
        string[] known = ["wallpaper64", "wallpaper32", "Lively", "Sucrose.Player", "Sucrose.Property", "DeskScapes"];
        foreach (var name in known)
        {
            try
            {
                var procs = Process.GetProcessesByName(name);
                bool found = procs.Length > 0;
                foreach (var p in procs) p.Dispose();
                if (found) return name.StartsWith("wallpaper", StringComparison.OrdinalIgnoreCase) ? "Wallpaper Engine" : name;
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// Places a live winter wallpaper window cleanly behind app windows without modifying real Windows wallpaper.
    /// - When layerMode == BehindAllWindows, OR layerMode == Auto and Wallpaper Engine / Lively is active:
    ///   uses a guaranteed top-level HWND_BOTTOM desktop backdrop (works 100% over Wallpaper Engine &amp; Windows 11 25H2,
    ///   locked strictly behind every normal app window via WM_WINDOWPOSCHANGING and 100% click-through!).
    /// - Otherwise embeds behind desktop icons via Windows 11 24H2/25H2 RaisedDesktop (Progman) or Classic WorkerW,
    ///   falling back cleanly to DesktopBackdrop if Progman/WorkerW is unavailable.
    /// </summary>
    public static WallpaperAttachResult AttachToDesktopWallpaperLayer(IntPtr hwnd, WinterWallpaperLayerMode layerMode = WinterWallpaperLayerMode.Auto)
    {
        if (hwnd == IntPtr.Zero)
            return new WallpaperAttachResult(WallpaperAttachMode.None, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        string? conflictEngine = layerMode == WinterWallpaperLayerMode.Auto ? DetectThirdPartyWallpaperEngine() : null;
        bool preferBackdrop = layerMode == WinterWallpaperLayerMode.BehindAllWindows || conflictEngine is not null;

        if (!preferBackdrop)
        {
            try
            {
                IntPtr progman = FindWindow("Progman", null);
                if (progman != IntPtr.Zero)
                {
                    // Ask Explorer/Progman to initialize the desktop wallpaper worker layer
                    SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), SMTO_NORMAL, 800, out _);

                    IntPtr progmanDefView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
                    IntPtr progmanWorkerW = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
                    int progmanEx = GetWindowLong(progman, GWL_EXSTYLE);

                    // Path A: Windows 11 24H2 / 25H2 Raised Desktop (Build 26100/26200+)
                    bool isRaisedDesktop = (progmanEx & WS_EX_NOREDIRECTIONBITMAP) != 0 ||
                                           (progmanDefView != IntPtr.Zero && progmanWorkerW != IntPtr.Zero);

                    if (isRaisedDesktop && (progmanDefView != IntPtr.Zero || progmanWorkerW != IntPtr.Zero))
                    {
                        SetParent(hwnd, progman);

                        int st = GetWindowLong(hwnd, GWL_STYLE);
                        SetWindowLong(hwnd, GWL_STYLE, (st & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME)) | WS_CHILD | WS_CLIPSIBLINGS);

                        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
                        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);

                        var (relX, relY, w, h) = ComputePrimaryRectInParent(progman);
                        IntPtr insertAfter = progmanDefView != IntPtr.Zero ? progmanDefView : HWND_TOP;
                        SetWindowPos(hwnd, insertAfter, relX, relY, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
                        if (progmanWorkerW != IntPtr.Zero)
                        {
                            SetWindowPos(progmanWorkerW, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                        }
                        ShowWindow(hwnd, SW_SHOWNOACTIVATE);
                        InvalidateRect(hwnd, IntPtr.Zero, false);

                        IntPtr prev = GetWindow(hwnd, GW_HWNDPREV);
                        IntPtr next = GetWindow(hwnd, GW_HWNDNEXT);
                        LogService.Info($"Winter live wallpaper attached via RaisedDesktop (Progman=0x{progman.ToInt64():X}, DefView=0x{progmanDefView.ToInt64():X}, WorkerW=0x{progmanWorkerW.ToInt64():X}, prev=0x{prev.ToInt64():X}, next=0x{next.ToInt64():X}, vis={IsWindowVisible(hwnd)}, rect={relX},{relY} {w}x{h}).");
                        return new WallpaperAttachResult(WallpaperAttachMode.RaisedProgman, progman, progmanDefView, progmanWorkerW);
                    }

                    // Path B: Classic Windows 10 & Windows 11 22H2–23H2 (sibling WorkerW behind SHELLDLL_DefView)
                    IntPtr siblingWorkerW = IntPtr.Zero;
                    EnumWindows((top, _) =>
                    {
                        IntPtr shellDefView = FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);
                        if (shellDefView != IntPtr.Zero)
                        {
                            siblingWorkerW = FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
                        }
                        return true;
                    }, IntPtr.Zero);

                    if (siblingWorkerW != IntPtr.Zero)
                    {
                        SetParent(hwnd, siblingWorkerW);

                        int st = GetWindowLong(hwnd, GWL_STYLE);
                        SetWindowLong(hwnd, GWL_STYLE, (st & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME)) | WS_CHILD | WS_CLIPSIBLINGS);

                        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
                        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);

                        var (relX, relY, w, h) = ComputePrimaryRectInParent(siblingWorkerW);
                        SetWindowPos(hwnd, IntPtr.Zero, relX, relY, w, h, SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
                        ShowWindow(hwnd, SW_SHOWNOACTIVATE);

                        LogService.Info($"Winter live wallpaper attached via Classic WorkerW (0x{siblingWorkerW.ToInt64():X}, vis={IsWindowVisible(hwnd)}, rect={relX},{relY} {w}x{h}).");
                        return new WallpaperAttachResult(WallpaperAttachMode.ClassicWorkerW, siblingWorkerW, IntPtr.Zero, siblingWorkerW);
                    }
                }
            }
            catch (Exception ex)
            {
                LogService.Warn($"Winter live wallpaper WorkerW attach warning: {ex.Message}");
            }
        }

        // Path C: Guaranteed Universal Desktop Backdrop (top-level HWND_BOTTOM behind ALL open app windows,
        // works 100% reliably over Wallpaper Engine & Windows 11 24H2/25H2 without touching Windows wallpaper!)
        int fbEx = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, fbEx | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
        int pw = Math.Max(320, GetSystemMetrics(SM_CXSCREEN));
        int ph = Math.Max(240, GetSystemMetrics(SM_CYSCREEN));
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, pw, ph, SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
        ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        LogService.Info($"Winter live wallpaper active via DesktopBackdrop HWND_BOTTOM ({pw}x{ph}, reason={(conflictEngine is not null ? $"detected {conflictEngine}" : layerMode.ToString())}).");
        return new WallpaperAttachResult(WallpaperAttachMode.DesktopBackdrop, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    public static void MaintainWallpaperPlacement(IntPtr hwnd, WallpaperAttachResult attach)
    {
        if (hwnd == IntPtr.Zero) return;

        switch (attach.Mode)
        {
            case WallpaperAttachMode.RaisedProgman:
                if (attach.ParentHwnd != IntPtr.Zero && IsWindow(attach.ParentHwnd))
                {
                    var (relX, relY, w, h) = ComputePrimaryRectInParent(attach.ParentHwnd);
                    IntPtr insertAfter = (attach.ShellDefViewHwnd != IntPtr.Zero && IsWindow(attach.ShellDefViewHwnd))
                        ? attach.ShellDefViewHwnd
                        : IntPtr.Zero;
                    SetWindowPos(hwnd, insertAfter, relX, relY, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                    if (attach.WorkerWHwnd != IntPtr.Zero && IsWindow(attach.WorkerWHwnd))
                        SetWindowPos(attach.WorkerWHwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                }
                break;

            case WallpaperAttachMode.ClassicWorkerW:
                if (attach.ParentHwnd != IntPtr.Zero && IsWindow(attach.ParentHwnd))
                {
                    var (relX, relY, w, h) = ComputePrimaryRectInParent(attach.ParentHwnd);
                    SetWindowPos(hwnd, IntPtr.Zero, relX, relY, w, h, SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                }
                break;

            case WallpaperAttachMode.DesktopBackdrop:
                SendToDesktopBottom(hwnd);
                break;
        }
    }

    public static void DetachFromDesktopWallpaperLayer(IntPtr hwnd, WallpaperAttachResult attach)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            if (attach.Mode is WallpaperAttachMode.RaisedProgman or WallpaperAttachMode.ClassicWorkerW)
            {
                SetParent(hwnd, IntPtr.Zero);
                int st = GetWindowLong(hwnd, GWL_STYLE);
                SetWindowLong(hwnd, GWL_STYLE, (st & ~WS_CHILD) | WS_POPUP);
            }
            if (attach.ParentHwnd != IntPtr.Zero && IsWindow(attach.ParentHwnd))
            {
                InvalidateRect(attach.ParentHwnd, IntPtr.Zero, true);
            }
            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
            {
                InvalidateRect(progman, IntPtr.Zero, true);
            }
        }
        catch { }
    }

    public static void SendToDesktopBottom(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private static (int RelX, int RelY, int Width, int Height) ComputePrimaryRectInParent(IntPtr parent)
    {
        int primaryW = Math.Max(320, GetSystemMetrics(SM_CXSCREEN));
        int primaryH = Math.Max(240, GetSystemMetrics(SM_CYSCREEN));
        int relX = 0;
        int relY = 0;

        if (parent != IntPtr.Zero && GetWindowRect(parent, out RECT pr))
        {
            relX = -pr.Left;
            relY = -pr.Top;
        }

        return (relX, relY, primaryW, primaryH);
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
        IntPtr wallpaperHwnd,
        IntPtr toolbarHwnd = default)
    {
        var result = new List<DesktopWindowRect>(16);
        var sb = new StringBuilder(128);
        double invScale = dpiScale > 0.1 ? 1.0 / dpiScale : 1.0;

        EnumWindows((hwnd, _) =>
        {
            if (hwnd == overlayHwnd || hwnd == wallpaperHwnd || (toolbarHwnd != IntPtr.Zero && hwnd == toolbarHwnd))
                return true;

            if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
                return true;

            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((ex & WS_EX_TOOLWINDOW) != 0)
                return true;

            // Skip click-through transparent overlays & non-activating helper backdrops (Discord/NVIDIA/Wallpaper overlays)
            if ((ex & WS_EX_NOACTIVATE) != 0)
                return true;
            if ((ex & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) == (WS_EX_LAYERED | WS_EX_TRANSPARENT))
                return true;
            if ((ex & WS_EX_LAYERED) != 0 &&
                GetLayeredWindowAttributes(hwnd, out uint _, out byte alpha, out uint lwaFlags) &&
                (lwaFlags & LWA_ALPHA) != 0 && alpha < 25)
            {
                return true;
            }

            // Skip UWP suspended/cloaked windows (Windows 10/11 hidden virtual desktop or background Store apps)
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            sb.Clear();
            GetClassName(hwnd, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
                or "Windows.UI.Core.CoreWindow" or "ApplicationFrameInputSinkWindow"
                or "EdgeUiInputTopWndClass" or "EdgeUiInputWndClass" or "DV2ControlHost"
                or "Shell_InputSwitchTopLevelWindow" or "XamlExplorerHostIslandWindow"
                or "DummyDWMListenerWindow" or "ForegroundStaging" or "MultitaskingViewFrame"
                or "TaskListThumbnailWnd")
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

            if (w < 120 || h < 60)
                return true;

            // Skip fully off-screen windows (keep maximized windows so falling snow stays strictly behind them!)
            if (right <= 0 || left >= screenWidthDip || bottom <= 0 || top >= screenHeightDip)
                return true;

            result.Add(new DesktopWindowRect(hwnd.ToInt64(), left, top, right, bottom));
            return result.Count < 24;
        }, IntPtr.Zero);

        return result;
    }
}
