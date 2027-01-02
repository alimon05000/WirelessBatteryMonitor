using WirelessBatteryMonitor.Localization;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;

namespace WirelessBatteryMonitor.Services.Tools;

public sealed class RightClickQrContextArgs : EventArgs
{
    public int ScreenX { get; init; }
    public int ScreenY { get; init; }
    public string? PreCapturedText { get; init; }
}

/// <summary>
/// Provides the seamless "Выделил ссылку -> Правая кнопка мыши -> Сделать в QR-код" experience across ALL Windows apps
/// (Chrome, Edge, Telegram, Discord, Notepad, etc.) using 100% NON-BLOCKING asynchronous Win32 Raw Input
/// (RIDEV_INPUTSINK on a dedicated background HWND_MESSAGE thread) — NEVER installs a synchronous WH_MOUSE_LL hook,
/// so even 8000 Hz gaming mice experience ZERO cursor stutter or freezing regardless of UI/GC activity.
/// Also registers the native Windows Explorer right-click menu entry for .url internet shortcuts.
/// </summary>
public sealed class RightClickQrService : IDisposable
{
    private const uint WM_INPUT = 0x00FF;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DESTROY = 0x0002;

    private const uint RID_INPUT = 0x10000003;
    private const uint RIM_TYPEMOUSE = 0;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RIDEV_REMOVE = 0x00000001;

    private const ushort RI_MOUSE_LEFT_BUTTON_DOWN = 0x0001;
    private const ushort RI_MOUSE_LEFT_BUTTON_UP = 0x0002;
    private const ushort RI_MOUSE_RIGHT_BUTTON_DOWN = 0x0004;
    private const ushort RI_MOUSE_RIGHT_BUTTON_UP = 0x0008;
    private const ushort RI_MOUSE_WHEEL = 0x0400;

    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate? lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct RAWMOUSE
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public ushort usButtonFlags;
        [FieldOffset(6)] public ushort usButtonData;
        [FieldOffset(8)] public uint ulRawButtons;
        [FieldOffset(12)] public int lLastX;
        [FieldOffset(16)] public int lLastY;
        [FieldOffset(20)] public uint ulExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUT_MOUSE
    {
        public RAWINPUTHEADER header;
        public RAWMOUSE mouse;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClass(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern unsafe uint GetRawInputData(
        IntPtr hRawInput,
        uint uiCommand,
        void* pData,
        ref uint pcbSize,
        uint cbSizeHeader);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private readonly Dispatcher _dispatcher;
    private readonly uint _currentPid;
    private readonly object _sync = new();

    private Thread? _rawInputThread;
    private IntPtr _messageHwnd;
    private WndProcDelegate? _wndProcKeepAlive;
    private volatile bool _enabled;
    private volatile bool _isPillCurrentlyOpen;
    private bool _disposed;

    // Selection gesture tracking (zero-alloc background state)
    private bool _isLeftDown;
    private POINT _leftDownPt;
    private long _lastLeftDownTick;
    private POINT _prevLeftDownPt;
    private long _lastSelectionGestureTick;

    public event EventHandler<RightClickQrContextArgs>? ShowRightClickQrPillRequested;
    public event EventHandler? DismissRightClickQrPillRequested;

    /// <summary>
    /// Optional hit-test callback so clicking the floating QR pill itself does not trigger dismissal before click fires.
    /// </summary>
    public Func<int, int, bool>? IsPointInsideQrPill { get; set; }

    public RightClickQrService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _currentPid = (uint)Environment.ProcessId;
    }

    public void NotifyPillVisibilityChanged(bool isVisible)
    {
        _isPillCurrentlyOpen = isVisible;
    }

    public void SetEnabled(bool enabled)
    {
        if (_disposed) return;
        _enabled = enabled;

        lock (_sync)
        {
            if (enabled && _rawInputThread is null)
            {
                StartRawInputThread();
            }
            else if (!enabled && _rawInputThread is not null)
            {
                StopRawInputThread();
                if (_isPillCurrentlyOpen)
                {
                    _isPillCurrentlyOpen = false;
                    _dispatcher.BeginInvoke(() => DismissRightClickQrPillRequested?.Invoke(this, EventArgs.Empty));
                }
            }
        }

        SyncExplorerUrlContextMenu(enabled);
    }

    private void StartRawInputThread()
    {
        _rawInputThread = new Thread(RawInputThreadProc)
        {
            Name = "WbmRawInputMouseListener",
            IsBackground = true
        };
        _rawInputThread.Start();
    }

    private void StopRawInputThread()
    {
        IntPtr hwnd = _messageHwnd;
        if (hwnd != IntPtr.Zero)
        {
            PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        var t = _rawInputThread;
        _rawInputThread = null;
        if (t is not null && t.IsAlive && t != Thread.CurrentThread)
        {
            t.Join(400);
        }
        _messageHwnd = IntPtr.Zero;
    }

    private void RawInputThreadProc()
    {
        IntPtr hInstance = GetModuleHandle(null);
        string className = $"WbmRawMouseSink_{Environment.ProcessId}_{Environment.TickCount64}";
        _wndProcKeepAlive = WndProc;

        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = _wndProcKeepAlive,
            hInstance = hInstance,
            lpszClassName = className
        };

        if (RegisterClassEx(ref wc) == 0)
            return;

        IntPtr hwnd = IntPtr.Zero;
        try
        {
            hwnd = CreateWindowEx(
                0,
                className,
                string.Empty,
                0,
                0, 0, 0, 0,
                HWND_MESSAGE,
                IntPtr.Zero,
                hInstance,
                IntPtr.Zero);

            if (hwnd == IntPtr.Zero)
                return;

            _messageHwnd = hwnd;

            var rid = new RAWINPUTDEVICE[]
            {
                new()
                {
                    usUsagePage = 0x01, // HID Generic Desktop
                    usUsage = 0x02,     // Mouse
                    dwFlags = RIDEV_INPUTSINK,
                    hwndTarget = hwnd
                }
            };

            if (!RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            {
                DestroyWindow(hwnd);
                return;
            }

            // Standard Win32 message loop — 100% passive & asynchronous, never delays cursor movement!
            while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            // Unregister Raw Input cleanly on exit
            rid[0].dwFlags = RIDEV_REMOVE;
            rid[0].hwndTarget = IntPtr.Zero;
            RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        }
        catch (Exception ex)
        {
            LogService.Warn($"Raw Input mouse listener warning: {ex.Message}");
        }
        finally
        {
            _messageHwnd = IntPtr.Zero;
            UnregisterClass(className, hInstance);
        }
    }

    private unsafe IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_INPUT && _enabled)
        {
            // Fast stack-allocated read (zero heap allocations, zero GC pressure!)
            RAWINPUT_MOUSE raw = default;
            uint size = (uint)sizeof(RAWINPUT_MOUSE);
            uint headerSize = (uint)sizeof(RAWINPUTHEADER);

            uint copied = GetRawInputData(lParam, RID_INPUT, &raw, ref size, headerSize);
            if (copied >= headerSize + 8 && raw.header.dwType == RIM_TYPEMOUSE)
            {
                ushort btn = raw.mouse.usButtonFlags;
                // Ignore pure mouse movements immediately (zero cursor impact even at 8000 Hz!)
                if (btn != 0)
                {
                    HandleRawMouseButtons(btn);
                }
            }
            return IntPtr.Zero;
        }

        if (msg == WM_CLOSE)
        {
            DestroyWindow(hwnd);
            return IntPtr.Zero;
        }

        if (msg == WM_DESTROY)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }

        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void HandleRawMouseButtons(ushort btnFlags)
    {
        bool relevant = (btnFlags & (RI_MOUSE_LEFT_BUTTON_DOWN | RI_MOUSE_LEFT_BUTTON_UP |
                                     RI_MOUSE_RIGHT_BUTTON_DOWN | RI_MOUSE_RIGHT_BUTTON_UP |
                                     RI_MOUSE_WHEEL)) != 0;
        if (!relevant)
            return;

        if (!GetCursorPos(out POINT pt))
            return;

        long now = Environment.TickCount64;

        if ((btnFlags & RI_MOUSE_LEFT_BUTTON_DOWN) != 0)
        {
            if (_isPillCurrentlyOpen)
            {
                // Hit-test pill on UI thread before dismissing so clicks on the pill itself still fire cleanly
                int cx = pt.X;
                int cy = pt.Y;
                _dispatcher.BeginInvoke(() =>
                {
                    if (IsPointInsideQrPill is null || !IsPointInsideQrPill(cx, cy))
                    {
                        _isPillCurrentlyOpen = false;
                        DismissRightClickQrPillRequested?.Invoke(this, EventArgs.Empty);
                    }
                });
            }

            // Detect double/triple-click selection (e.g. clicking browser address bar or double-clicking a link)
            int dxPrev = Math.Abs(pt.X - _prevLeftDownPt.X);
            int dyPrev = Math.Abs(pt.Y - _prevLeftDownPt.Y);
            if (now - _lastLeftDownTick <= 550 && dxPrev <= 8 && dyPrev <= 8)
            {
                _lastSelectionGestureTick = now;
            }

            _isLeftDown = true;
            _leftDownPt = pt;
            _prevLeftDownPt = pt;
            _lastLeftDownTick = now;
        }

        if ((btnFlags & RI_MOUSE_LEFT_BUTTON_UP) != 0)
        {
            if (_isLeftDown)
            {
                _isLeftDown = false;
                int dx = Math.Abs(pt.X - _leftDownPt.X);
                int dy = Math.Abs(pt.Y - _leftDownPt.Y);
                if (dx >= 12 || dy >= 12)
                {
                    _lastSelectionGestureTick = now;
                }
            }
        }

        if ((btnFlags & (RI_MOUSE_RIGHT_BUTTON_DOWN | RI_MOUSE_WHEEL)) != 0)
        {
            if (_isPillCurrentlyOpen)
            {
                _isPillCurrentlyOpen = false;
                _dispatcher.BeginInvoke(() => DismissRightClickQrPillRequested?.Invoke(this, EventArgs.Empty));
            }
        }

        if ((btnFlags & RI_MOUSE_RIGHT_BUTTON_UP) != 0)
        {
            // Ignore right-clicks inside our own application windows
            IntPtr targetHwnd = WindowFromPoint(pt);
            GetWindowThreadProcessId(targetHwnd, out uint targetPid);
            if (targetPid != _currentPid)
            {
                bool hadRecentSelectionGesture = (now - _lastSelectionGestureTick) <= 7000;
                int sx = pt.X;
                int sy = pt.Y;
                _ = HandleExternalRightClickAsync(sx, sy, hadRecentSelectionGesture);
            }
        }
    }

    private async Task HandleExternalRightClickAsync(int screenX, int screenY, bool hadRecentSelectionGesture)
    {
        try
        {
            // Zero-side-effect UIA check first (works even if user selected text with Ctrl+A / Shift+Arrows!)
            string? selectedText = await Task.Run(SelectionCaptureService.TryGetSelectionViaUia);

            if (!string.IsNullOrWhiteSpace(selectedText) || hadRecentSelectionGesture)
            {
                _isPillCurrentlyOpen = true;
                await _dispatcher.InvokeAsync(() =>
                {
                    ShowRightClickQrPillRequested?.Invoke(this, new RightClickQrContextArgs
                    {
                        ScreenX = screenX,
                        ScreenY = screenY,
                        PreCapturedText = selectedText
                    });
                });
            }
        }
        catch { }
    }

    /// <summary>
    /// Registers/removes the native Windows Explorer right-click entry "Сделать в QR-код" for .url internet shortcuts (HKCU, no admin needed).
    /// </summary>
    public static void SyncExplorerUrlContextMenu(bool enabled)
    {
        const string shellKeyPath = @"Software\Classes\InternetShortcut\shell\WirelessBatteryMonitorQr";
        try
        {
            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath) || !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    return;

                using var key = Registry.CurrentUser.CreateSubKey(shellKeyPath);
                key.SetValue(null, UiText.Get("Сделать в QR-код"));
                key.SetValue("Icon", $"\"{exePath}\",0");

                using var cmdKey = key.CreateSubKey("command");
                cmdKey.SetValue(null, $"\"{exePath}\" --qr-file \"%1\"");
            }
            else
            {
                Registry.CurrentUser.DeleteSubKeyTree(shellKeyPath, throwOnMissingSubKey: false);
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"Explorer QR menu registration warning: {ex.Message}");
        }
    }

    /// <summary>
    /// Parses a Windows .url shortcut file to extract its target URL.
    /// </summary>
    public static string? ExtractUrlFromShortcutFile(string filePath)
    {
        try
        {
            if (!System.IO.File.Exists(filePath)) return null;
            foreach (var line in System.IO.File.ReadLines(filePath))
            {
                if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                    return line[4..].Trim();
            }
        }
        catch { }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _enabled = false;
        lock (_sync)
        {
            StopRawInputThread();
        }
    }
}
