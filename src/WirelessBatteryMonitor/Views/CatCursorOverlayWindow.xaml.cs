using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Tools;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Ultra-lightweight 172x172 hardware-layered click-through overlay window that renders the animated Cat Cursor
/// at 60 FPS with ZERO low-level mouse hooks (uses GetCursorPos + GetAsyncKeyState + non-blocking WM_INPUT wheel).
/// </summary>
public partial class CatCursorOverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private const int WM_INPUT = 0x00FF;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RIM_TYPEMOUSE = 0;
    private const ushort RI_MOUSE_WHEEL = 0x0400;

    private const int VK_LBUTTON = 0x01;
    private const int VK_RBUTTON = 0x02;
    private const int VK_MBUTTON = 0x04;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RAWMOUSE
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public ushort usButtonFlags;
        [FieldOffset(6)] public short usButtonData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public WinterDesktopNative.POINT ptScreenPos;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

    private readonly IntPtr _waitCursor;
    private readonly IntPtr _appStartingCursor;
    private readonly CatCursorCanvas _canvas;
    private readonly CatCursorEngine _engine = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private IntPtr _hwnd;
    private double _lastFrameSec;
    private int _pendingWheelDelta;
    private bool _running;
    private double _dpiX = 1.0;
    private double _dpiY = 1.0;
    private CatCursorSettings _settings = new();

    public CatCursorOverlayWindow()
    {
        InitializeComponent();
        _waitCursor = LoadCursor(IntPtr.Zero, new IntPtr(32514));        // IDC_WAIT
        _appStartingCursor = LoadCursor(IntPtr.Zero, new IntPtr(32650)); // IDC_APPSTARTING

        _canvas = new CatCursorCanvas(_engine);
        HostGrid.Children.Add(_canvas);
    }

    public void UpdateSettings(CatCursorSettings settings)
    {
        _settings = settings;
        _canvas.UpdateAppearance(settings.Variant, settings.Scale);
    }

    public void TriggerVolumeMeow()
    {
        if (_running && _settings.MeowOnVolumeChange)
            _engine.TriggerMeow();
    }

    public void StartOverlay()
    {
        if (_running) return;
        _running = true;
        _lastFrameSec = _clock.Elapsed.TotalSeconds;
        Show();
        CompositionTarget.Rendering += OnCompositionRendering;
    }

    public void StopOverlay()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnCompositionRendering;
        Hide();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;

        int ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        SetWindowLong(_hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED);

        var dpi = VisualTreeHelper.GetDpi(this);
        _dpiX = dpi.DpiScaleX;
        _dpiY = dpi.DpiScaleY;

        // Non-blocking Raw Input mouse wheel listener (never hooks or stalls mouse pointer!)
        try
        {
            var rid = new[]
            {
                new RAWINPUTDEVICE
                {
                    usUsagePage = 0x01,
                    usUsage = 0x02,
                    dwFlags = RIDEV_INPUTSINK,
                    hwndTarget = _hwnd
                }
            };
            RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        }
        catch { }

        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_INPUT && _running)
        {
            uint size = 0;
            uint hdrSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
            if (GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, hdrSize) == 0 && size >= hdrSize + 12 && size <= 128)
            {
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (GetRawInputData(lParam, RID_INPUT, buf, ref size, hdrSize) == size)
                    {
                        var hdr = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
                        if (hdr.dwType == RIM_TYPEMOUSE)
                        {
                            var mouse = Marshal.PtrToStructure<RAWMOUSE>(buf + (int)hdrSize);
                            if ((mouse.usButtonFlags & RI_MOUSE_WHEEL) != 0 && mouse.usButtonData != 0)
                            {
                                Interlocked.Add(ref _pendingWheelDelta, mouse.usButtonData);
                            }
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
        }

        return IntPtr.Zero;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (!_running || _hwnd == IntPtr.Zero) return;

        double nowSec = _clock.Elapsed.TotalSeconds;
        double dt = nowSec - _lastFrameSec;
        if (dt < 0.014) return; // Smooth ~60-72 FPS cap so GPU stays <0.2%
        _lastFrameSec = nowSec;

        if (!WinterDesktopNative.GetCursorPos(out var pt))
            return;

        bool lmb = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
        bool rmb = (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0;
        bool mmb = (GetAsyncKeyState(VK_MBUTTON) & 0x8000) != 0;
        int wheel = Interlocked.Exchange(ref _pendingWheelDelta, 0);

        bool busy = false;
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (GetCursorInfo(ref ci))
            busy = ci.hCursor == _waitCursor || ci.hCursor == _appStartingCursor;

        _engine.Update(dt, pt.X, pt.Y, lmb, rmb, mmb, wheel, busy, _settings);

        // Position overlay window cleanly around cursor hotspot
        int winW = (int)Math.Round(Width * _dpiX);
        int winH = (int)Math.Round(Height * _dpiY);
        int offsetX = _settings.Mode == CatCursorMode.CompanionNearCursor ? (int)Math.Round(24 * _dpiX) : 0;
        int offsetY = _settings.Mode == CatCursorMode.CompanionNearCursor ? (int)Math.Round(22 * _dpiY) : (int)Math.Round(8 * _dpiY);

        int x = pt.X - winW / 2 + offsetX;
        int y = pt.Y - winH / 2 + offsetY;
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);

        _canvas.InvalidateVisual();
    }

    private sealed class CatCursorCanvas : FrameworkElement
    {
        private readonly CatCursorEngine _engine;
        private CatCursorVariant _variant = CatCursorVariant.Black;
        private double _scale = 1.0;

        public CatCursorCanvas(CatCursorEngine engine)
        {
            _engine = engine;
            IsHitTestVisible = false;
        }

        public void UpdateAppearance(CatCursorVariant variant, double scale)
        {
            _variant = variant;
            _scale = Math.Clamp(scale, 0.65, 1.5);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            CatCursorRenderer.DrawCat(
                dc,
                ActualWidth / 2.0,
                ActualHeight / 2.0 + 22.0,
                _scale * 1.15,
                _variant,
                _engine,
                showBones: false,
                dpiScale: dpi);
        }
    }
}
