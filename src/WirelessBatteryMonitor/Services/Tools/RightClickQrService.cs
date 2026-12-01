using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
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
/// (Chrome, Edge, Telegram, Discord, Notepad, etc.) via a non-blocking WH_MOUSE_LL hook that detects text selection
/// + right-click without stealing focus or interfering with native context menus.
/// Also registers the native Windows Explorer right-click menu entry for .url internet shortcuts.
/// </summary>
public sealed class RightClickQrService : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_MOUSEWHEEL = 0x020A;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private readonly Dispatcher _dispatcher;
    private readonly uint _currentPid;
    private LowLevelMouseProc? _hookDelegate;
    private IntPtr _hookHandle;
    private bool _enabled;
    private bool _disposed;

    // Selection gesture tracking (purely lightweight timestamps/coords inside hook)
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

    public void SetEnabled(bool enabled)
    {
        if (_disposed) return;
        _enabled = enabled;

        if (enabled && _hookHandle == IntPtr.Zero)
        {
            _hookDelegate = HookCallback;
            using var proc = Process.GetCurrentProcess();
            IntPtr hMod = GetModuleHandle(proc.MainModule?.ModuleName);
            _hookHandle = SetWindowsHookEx(WH_MOUSE_LL, _hookDelegate, hMod, 0);
        }
        else if (!enabled && _hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
            DismissRightClickQrPillRequested?.Invoke(this, EventArgs.Empty);
        }

        SyncExplorerUrlContextMenu(enabled);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _enabled)
        {
            int msg = wParam.ToInt32();
            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            long now = Environment.TickCount64;

            if (msg == WM_LBUTTONDOWN)
            {
                // Dismiss any open QR context pill if user clicks outside it
                if (IsPointInsideQrPill is null || !IsPointInsideQrPill(data.pt.X, data.pt.Y))
                {
                    _dispatcher.BeginInvoke(() => DismissRightClickQrPillRequested?.Invoke(this, EventArgs.Empty));
                }

                // Detect double/triple-click selection (e.g. clicking browser address bar or double-clicking a link)
                int dxPrev = Math.Abs(data.pt.X - _prevLeftDownPt.X);
                int dyPrev = Math.Abs(data.pt.Y - _prevLeftDownPt.Y);
                if (now - _lastLeftDownTick <= 550 && dxPrev <= 8 && dyPrev <= 8)
                {
                    _lastSelectionGestureTick = now;
                }

                _isLeftDown = true;
                _leftDownPt = data.pt;
                _prevLeftDownPt = data.pt;
                _lastLeftDownTick = now;
            }
            else if (msg == WM_LBUTTONUP)
            {
                if (_isLeftDown)
                {
                    _isLeftDown = false;
                    int dx = Math.Abs(data.pt.X - _leftDownPt.X);
                    int dy = Math.Abs(data.pt.Y - _leftDownPt.Y);
                    if (dx >= 12 || dy >= 12)
                    {
                        _lastSelectionGestureTick = now;
                    }
                }
            }
            else if (msg == WM_RBUTTONDOWN || msg == WM_MOUSEWHEEL)
            {
                _dispatcher.BeginInvoke(() => DismissRightClickQrPillRequested?.Invoke(this, EventArgs.Empty));
            }
            else if (msg == WM_RBUTTONUP)
            {
                // Ignore right-clicks inside our own application windows
                IntPtr targetHwnd = WindowFromPoint(data.pt);
                GetWindowThreadProcessId(targetHwnd, out uint targetPid);
                if (targetPid != _currentPid)
                {
                    bool hadRecentSelectionGesture = (now - _lastSelectionGestureTick) <= 7000;
                    int sx = data.pt.X;
                    int sy = data.pt.Y;
                    _ = HandleExternalRightClickAsync(sx, sy, hadRecentSelectionGesture);
                }
            }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private async Task HandleExternalRightClickAsync(int screenX, int screenY, bool hadRecentSelectionGesture)
    {
        try
        {
            // Zero-side-effect UIA check first (works even if user selected text with Ctrl+A / Shift+Arrows!)
            string? selectedText = await Task.Run(SelectionCaptureService.TryGetSelectionViaUia);

            if (!string.IsNullOrWhiteSpace(selectedText) || hadRecentSelectionGesture)
            {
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
                key.SetValue(null, "Сделать в QR-код");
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
        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }
}
