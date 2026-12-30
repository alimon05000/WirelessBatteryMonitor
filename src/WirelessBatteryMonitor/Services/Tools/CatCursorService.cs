using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Views;

namespace WirelessBatteryMonitor.Services.Tools;

/// <summary>
/// Orchestrates the system-wide animated Cat Cursor ("Кот-курсор"):
/// - Manages the 60 FPS transparent click-through CatCursorOverlayWindow
/// - In ReplaceArrowWithDot mode, replaces OCR_NORMAL &amp; OCR_HAND with a crisp 7px precision hotspot dot
///   (zero external files, zero registry edits, guaranteed restore via SPI_SETCURSORS on exit/disable/fullscreen games)
/// - Automatically pauses in fullscreen games and triggers MEOW! on system volume changes.
/// </summary>
public sealed class CatCursorService : IDisposable
{
    private const uint OCR_NORMAL = 32512;
    private const uint OCR_HAND = 32649;
    private const uint SPI_SETCURSORS = 0x0057;
    private const int SM_CXCURSOR = 13;

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSystemCursor(IntPtr hcur, uint id);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    private readonly SettingsService _settingsService;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _fullscreenTimer;

    private CatCursorOverlayWindow? _overlay;
    private bool _dotCursorApplied;
    private bool _pausedForFullscreen;
    private bool _disposed;

    public CatCursorService(SettingsService settingsService, Dispatcher dispatcher)
    {
        _settingsService = settingsService;
        _dispatcher = dispatcher;
        _fullscreenTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(550)
        };
        _fullscreenTimer.Tick += OnFullscreenCheckTick;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    public void ApplyCurrentSettings()
    {
        if (_disposed) return;

        var cfg = _settingsService.Current.CatCursor;
        cfg.Normalize();

        if (!cfg.Enabled)
        {
            StopAll();
            return;
        }

        _fullscreenTimer.Start();
        bool paused = cfg.AutoPauseInFullscreenGames && TaskbarNative.IsFullscreenAppActive(IntPtr.Zero);
        _pausedForFullscreen = paused;

        if (paused)
        {
            _overlay?.StopOverlay();
            RestoreSystemCursorsIfApplied();
            return;
        }

        _overlay ??= new CatCursorOverlayWindow();
        _overlay.UpdateSettings(cfg);
        _overlay.StartOverlay();

        if (cfg.Mode == CatCursorMode.ReplaceArrowWithDot)
            ApplyPrecisionDotCursor();
        else
            RestoreSystemCursorsIfApplied();
    }

    public void NotifyVolumeChanged()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() => _overlay?.TriggerVolumeMeow());
    }

    private void OnFullscreenCheckTick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        var cfg = _settingsService.Current.CatCursor;
        if (!cfg.Enabled)
        {
            _fullscreenTimer.Stop();
            return;
        }

        bool shouldPause = cfg.AutoPauseInFullscreenGames && TaskbarNative.IsFullscreenAppActive(IntPtr.Zero);
        if (shouldPause != _pausedForFullscreen)
        {
            ApplyCurrentSettings();
        }
    }

    private void StopAll()
    {
        _fullscreenTimer.Stop();
        _pausedForFullscreen = false;
        _overlay?.StopOverlay();
        RestoreSystemCursorsIfApplied();
    }

    private void ApplyPrecisionDotCursor()
    {
        if (_dotCursorApplied) return;
        try
        {
            int size = Math.Clamp(GetSystemMetrics(SM_CXCURSOR), 32, 64);
            int center = size / 2;

            using var bmp = RenderPrecisionDotBitmap(size);
            IntPtr hNormal = CreateCursorFromBitmap(bmp, center, center);
            if (hNormal != IntPtr.Zero && !SetSystemCursor(hNormal, OCR_NORMAL))
                DestroyIcon(hNormal);

            IntPtr hHand = CreateCursorFromBitmap(bmp, center, center);
            if (hHand != IntPtr.Zero && !SetSystemCursor(hHand, OCR_HAND))
                DestroyIcon(hHand);

            _dotCursorApplied = true;
        }
        catch (Exception ex)
        {
            LogService.Warn($"Cat cursor precision dot warning: {ex.Message}");
        }
    }

    private void RestoreSystemCursorsIfApplied()
    {
        if (!_dotCursorApplied) return;
        try
        {
            SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, 0);
            _dotCursorApplied = false;
        }
        catch { }
    }

    /// <summary>
    /// Renders a surgical 7px precision hotspot dot (white halo + soft dark ring + subtle warm center)
    /// matching the video's clean minimal pointer dot while the animated Cat performs actions right beside it.
    /// </summary>
    public static Bitmap RenderPrecisionDotBitmap(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        float c = size / 2f;
        float r = Math.Max(3.2f, size * 0.11f);
        using var haloBrush = new SolidBrush(Color.FromArgb(230, 255, 255, 255));
        using var coreBrush = new SolidBrush(Color.FromArgb(220, 42, 42, 48));
        using var ringPen = new Pen(Color.FromArgb(200, 255, 255, 255), 1.4f);

        g.FillEllipse(haloBrush, c - r - 1.2f, c - r - 1.2f, (r + 1.2f) * 2, (r + 1.2f) * 2);
        g.FillEllipse(coreBrush, c - r * 0.72f, c - r * 0.72f, r * 1.44f, r * 1.44f);
        g.DrawEllipse(ringPen, c - r, c - r, r * 2, r * 2);

        return bmp;
    }

    private static IntPtr CreateCursorFromBitmap(Bitmap bmp, int hotspotX, int hotspotY)
    {
        IntPtr hColor = bmp.GetHbitmap(Color.FromArgb(0));
        using var maskBmp = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format1bppIndexed);
        IntPtr hMask = maskBmp.GetHbitmap();

        try
        {
            var info = new ICONINFO
            {
                fIcon = false,
                xHotspot = hotspotX,
                yHotspot = hotspotY,
                hbmMask = hMask,
                hbmColor = hColor
            };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            if (hColor != IntPtr.Zero) DeleteObject(hColor);
            if (hMask != IntPtr.Zero) DeleteObject(hMask);
        }
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        RestoreSystemCursorsIfApplied();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        StopAll();
        try { _overlay?.Close(); } catch { }
        _overlay = null;
    }
}
