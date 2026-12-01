using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Native Win32/WinForms layered host window for Live Winter Wallpapers ("Домик в зимнем лесу" &amp; "Зимнее крыльцо").
/// Unlike WPF top-level windows (whose MILCore DX9 swapchain stops presenting when reparented as a WS_EX_LAYERED child
/// into Explorer's WS_EX_NOREDIRECTIONBITMAP Progman on Windows 11 24H2/25H2), a native WinForms GDI window with
/// WS_EX_LAYERED + SetLayeredWindowAttributes(255) composites reliably behind SHELLDLL_DefView desktop icons
/// across Windows 10 and Windows 11 (22H2, 23H2, 24H2, 25H2) on all GPU drivers.
/// </summary>
public sealed class WinterWallpaperHost : Form
{
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_CLIPSIBLINGS = 0x04000000;

    private readonly WinterWallpaperRenderer _wpfRenderer;
    private RenderTargetBitmap? _rtb;
    private Bitmap? _gdiFrame;
    private int _renderW;
    private int _renderH;
    private WallpaperAttachResult _attach;
    private bool _isAttached;
    private bool _hasRenderedOnce;
    private int _frameSkipCounter;

    public IntPtr Hwnd => IsHandleCreated ? Handle : IntPtr.Zero;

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

    public void ShowAndAttach(WinterWallpaperScene scene, double elapsedSeconds)
    {
        RenderSceneToBuffer(scene, elapsedSeconds, force: true);

        if (!Visible)
        {
            Show();
        }

        if (!_isAttached && IsHandleCreated)
        {
            _attach = WinterDesktopNative.AttachToDesktopWallpaperLayer(Handle);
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

        // Smooth 15 FPS for gentle chimney smoke, stars, lantern sway & garlands (tiny CPU footprint!)
        if (!force && _hasRenderedOnce && (++_frameSkipCounter % 2 != 0))
            return;

        RenderSceneToBuffer(scene, elapsedSeconds, force);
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
        // Render at crisp up to 1600px wide (exact monitor aspect ratio) for razor-sharp quality & tiny CPU usage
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

    private void RenderSceneToBuffer(WinterWallpaperScene scene, double elapsedSeconds, bool force)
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
