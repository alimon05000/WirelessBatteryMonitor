using System.Windows;
using System.Windows.Interop;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Views;

public partial class WinterWallpaperWindow : Window
{
    public IntPtr Hwnd { get; private set; }
    private WallpaperAttachResult _attach;
    private bool _isAttached;

    public WinterWallpaperWindow()
    {
        InitializeComponent();
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;
        Loaded += OnWindowLoaded;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Hwnd = new WindowInteropHelper(this).Handle;
        // Start anchored cleanly behind normal windows immediately before Loaded completes
        WinterDesktopNative.MakeClickThroughOverlay(Hwnd);
        WinterDesktopNative.SendToDesktopBottom(Hwnd);
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (Hwnd == IntPtr.Zero)
            Hwnd = new WindowInteropHelper(this).Handle;

        // Use SoftwareOnly render target for the reparented wallpaper window so DWM composites
        // WS_EX_LAYERED + SetParent(Progman) reliably across NVIDIA/AMD/Intel on Windows 11 24H2/25H2!
        if (HwndSource.FromHwnd(Hwnd)?.CompositionTarget is HwndTarget target)
            target.RenderMode = RenderMode.SoftwareOnly;

        // Attach to Progman (Win11 24H2/25H2 RaisedDesktop) or WorkerW (Win10/Win11 22H2-23H2)
        // AFTER WPF has fully initialized its render target so the frame paints immediately!
        _attach = WinterDesktopNative.AttachToDesktopWallpaperLayer(Hwnd);
        _isAttached = _attach.Mode != WallpaperAttachMode.None;
        WallpaperRenderer.InvalidateVisual();
    }

    public void SyncToPrimaryScreen()
    {
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;

        if (_isAttached && Hwnd != IntPtr.Zero)
        {
            WinterDesktopNative.MaintainWallpaperPlacement(Hwnd, _attach);
        }
        else
        {
            Left = 0;
            Top = 0;
        }
    }

    public void MaintainLayering()
    {
        if (_isAttached && Hwnd != IntPtr.Zero && IsVisible)
        {
            WinterDesktopNative.MaintainWallpaperPlacement(Hwnd, _attach);
        }
    }

    public void UpdateFrame(WinterWallpaperScene scene, double elapsedSeconds)
    {
        WallpaperRenderer.UpdateFrame(scene, elapsedSeconds);
    }

    public void ShutdownCleanly()
    {
        if (_isAttached && Hwnd != IntPtr.Zero)
        {
            WinterDesktopNative.DetachFromDesktopWallpaperLayer(Hwnd, _attach);
            _isAttached = false;
        }
        Close();
    }
}
