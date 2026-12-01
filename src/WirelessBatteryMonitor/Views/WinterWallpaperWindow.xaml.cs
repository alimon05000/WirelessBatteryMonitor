using System.Windows;
using System.Windows.Interop;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Views;

public partial class WinterWallpaperWindow : Window
{
    public IntPtr Hwnd { get; private set; }
    private bool _attachedToWorkerW;

    public WinterWallpaperWindow()
    {
        InitializeComponent();
        SyncToPrimaryScreen();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Hwnd = new WindowInteropHelper(this).Handle;
        _attachedToWorkerW = WinterDesktopNative.AttachToDesktopWallpaperLayer(Hwnd);
    }

    public void SyncToPrimaryScreen()
    {
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;
        if (_attachedToWorkerW && Hwnd != IntPtr.Zero)
        {
            WinterDesktopNative.AlignWallpaperToPrimaryMonitor(Hwnd);
        }
        else
        {
            Left = 0;
            Top = 0;
        }
    }

    public void KeepBehindAppsIfFallback()
    {
        if (!_attachedToWorkerW && Hwnd != IntPtr.Zero && IsVisible)
        {
            WinterDesktopNative.SendToDesktopBottom(Hwnd);
        }
    }

    public void UpdateFrame(WinterWallpaperScene scene, double elapsedSeconds)
    {
        WallpaperRenderer.UpdateFrame(scene, elapsedSeconds);
    }

    public void ShutdownCleanly()
    {
        if (_attachedToWorkerW && Hwnd != IntPtr.Zero)
        {
            WinterDesktopNative.DetachFromDesktopWallpaperLayer(Hwnd);
            _attachedToWorkerW = false;
        }
        Close();
    }
}
