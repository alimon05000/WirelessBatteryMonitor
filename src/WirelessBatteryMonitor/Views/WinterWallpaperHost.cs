using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Native Win32/WinForms layered host window for Live Winter Wallpapers ("Домик в зимнем лесу" &amp; "Зимнее крыльцо").
/// Supports BOTH:
/// - DesktopBackdrop (HWND_BOTTOM top-level locked behind every app window via WM_WINDOWPOSCHANGING &amp; HTTRANSPARENT):
///   100% guaranteed visible immediately even when Steam Wallpaper Engine / Lively is running and on Windows 11 24H2/25H2!
/// - Embedded Progman / WorkerW behind desktop icons when no third-party wallpaper engine is active.
/// </summary>
public sealed class WinterWallpaperHost : Form
{
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_CLIPSIBLINGS = 0x04000000;

    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const int WM_NCHITTEST = 0x0084;
    private static readonly IntPtr HTTRANSPARENT = new(-1);
    private static readonly IntPtr HWND_BOTTOM = new(1);
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    private readonly WinterWallpaperRenderer _wpfRenderer;
    private RenderTargetBitmap? _rtb;
    private Bitmap? _gdiFrame;
    private int _renderW;
    private int _renderH;
    private WallpaperAttachResult _attach;
    private bool _isAttached;
    private bool _hasRenderedOnce;
    private double _lastRenderedElapsed = double.NegativeInfinity;

    public IntPtr Hwnd => IsHandleCreated ? Handle : IntPtr.Zero;
    public WinterWallpaperLayerMode AppliedLayerMode { get; private set; }
    internal WallpaperAttachMode ActiveAttachMode => _attach.Mode;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= WS_CLIPSIBLINGS;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    public WinterWallpaperHost()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = System.Drawing.Color.FromArgb(10, 18, 42);
        Text = "WinterWallpaper";

        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer,
            true);
        UpdateStyles();

        var primary = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        Bounds = primary;

        _wpfRenderer = new WinterWallpaperRenderer();
        EnsureRenderBuffers(primary.Width, primary.Height);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WinterDesktopNative.ApplyOpaqueLayeredAttributes(Handle);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST)
        {
            m.Result = HTTRANSPARENT;
            return;
        }

        if (m.Msg == WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)MA_NOACTIVATE;
            return;
        }

        // In DesktopBackdrop mode, physically lock Z-order strictly to HWND_BOTTOM behind ALL open app windows!
        if (m.Msg == WM_WINDOWPOSCHANGING && _attach.Mode == WallpaperAttachMode.DesktopBackdrop && m.LParam != IntPtr.Zero)
        {
            var wp = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
            wp.hwndInsertAfter = HWND_BOTTOM;
            wp.flags = (wp.flags & ~SWP_NOZORDER) | SWP_NOACTIVATE;
            Marshal.StructureToPtr(wp, m.LParam, false);
        }

        base.WndProc(ref m);
    }

    public void ShowAndAttach(WinterWallpaperScene scene, double elapsedSeconds, WinterWallpaperLayerMode layerMode)
    {
        AppliedLayerMode = layerMode;
        RenderSceneToBuffer(scene, elapsedSeconds);

        // Pre-lock to DesktopBackdrop before Show() when behind-all-windows mode is expected so it never flashes over Settings!
        if (layerMode == WinterWallpaperLayerMode.BehindAllWindows ||
            (layerMode == WinterWallpaperLayerMode.Auto && WinterDesktopNative.DetectThirdPartyWallpaperEngine() is not null))
        {
            _attach = new WallpaperAttachResult(WallpaperAttachMode.DesktopBackdrop, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        }

        if (!Visible)
        {
            Show();
        }

        if (!_isAttached && IsHandleCreated)
        {
            _attach = WinterDesktopNative.AttachToDesktopWallpaperLayer(Handle, layerMode);
            _isAttached = _attach.Mode != WallpaperAttachMode.None;
        }

        Invalidate();
        Update();
    }

    public void SyncToPrimaryScreen()
    {
        var primary = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        EnsureRenderBuffers(primary.Width, primary.Height);

        if (_isAttached && IsHandleCreated)
        {
            WinterDesktopNative.MaintainWallpaperPlacement(Handle, _attach);
        }
        else
        {
            Bounds = primary;
        }
    }

    public void MaintainLayering()
    {
        if (_isAttached && IsHandleCreated && Visible)
        {
            WinterDesktopNative.MaintainWallpaperPlacement(Handle, _attach);
        }
    }

    public void UpdateFrame(WinterWallpaperScene scene, double elapsedSeconds, bool force = false)
    {
        if (IsDisposed || scene == WinterWallpaperScene.None)
            return;

        // Time-based ~13.3 FPS throttle for gentle chimney smoke, stars, lantern sway & garlands
        // (stays light and consistent even when the snow overlay runs at 60–144 FPS!)
        if (!force && _hasRenderedOnce && (elapsedSeconds - _lastRenderedElapsed) < 0.075 && elapsedSeconds >= _lastRenderedElapsed)
            return;

        _lastRenderedElapsed = elapsedSeconds;
        RenderSceneToBuffer(scene, elapsedSeconds);
        if (IsHandleCreated && Visible)
        {
            Invalidate();
        }
    }

    public void ShutdownCleanly()
    {
        if (_isAttached && IsHandleCreated)
        {
            WinterDesktopNative.DetachFromDesktopWallpaperLayer(Handle, _attach);
            _isAttached = false;
        }

        try { Hide(); } catch { }
        try { Close(); } catch { }
        Dispose();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // Prevent flicker; OnPaint draws the full opaque winter scene
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_gdiFrame is not null)
        {
            e.Graphics.CompositingMode = CompositingMode.SourceCopy;
            e.Graphics.InterpolationMode = InterpolationMode.Bilinear;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.DrawImage(_gdiFrame, ClientRectangle);
        }
        else
        {
            using var bg = new SolidBrush(BackColor);
            e.Graphics.FillRectangle(bg, ClientRectangle);
        }
    }

    private void EnsureRenderBuffers(int screenW, int screenH)
    {
        double scale = screenW > 1600 ? 1600.0 / screenW : 1.0;
        int targetW = Math.Max(320, (int)Math.Round(screenW * scale));
        int targetH = Math.Max(200, (int)Math.Round(screenH * scale));

        if (targetW == _renderW && targetH == _renderH && _rtb is not null && _gdiFrame is not null)
            return;

        _renderW = targetW;
        _renderH = targetH;

        _wpfRenderer.Width = _renderW;
        _wpfRenderer.Height = _renderH;
        _wpfRenderer.Measure(new System.Windows.Size(_renderW, _renderH));
        _wpfRenderer.Arrange(new Rect(0, 0, _renderW, _renderH));

        _rtb = new RenderTargetBitmap(_renderW, _renderH, 96, 96, PixelFormats.Pbgra32);

        _gdiFrame?.Dispose();
        _gdiFrame = new Bitmap(_renderW, _renderH, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        _hasRenderedOnce = false;
    }

    private void RenderSceneToBuffer(WinterWallpaperScene scene, double elapsedSeconds)
    {
        if (_rtb is null || _gdiFrame is null)
            return;

        _wpfRenderer.UpdateFrame(scene, elapsedSeconds);
        _wpfRenderer.Measure(new System.Windows.Size(_renderW, _renderH));
        _wpfRenderer.Arrange(new Rect(0, 0, _renderW, _renderH));
        _wpfRenderer.UpdateLayout();

        _rtb.Clear();
        _rtb.Render(_wpfRenderer);

        var rect = new Rectangle(0, 0, _renderW, _renderH);
        var data = _gdiFrame.LockBits(rect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            _rtb.CopyPixels(Int32Rect.Empty, data.Scan0, data.Stride * _renderH, data.Stride);
        }
        finally
        {
            _gdiFrame.UnlockBits(data);
        }

        _hasRenderedOnce = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _gdiFrame?.Dispose();
            _gdiFrame = null;
        }
        base.Dispose(disposing);
    }
}
