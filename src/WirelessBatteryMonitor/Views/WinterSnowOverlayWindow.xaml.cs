using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Winter;

namespace WirelessBatteryMonitor.Views;

public partial class WinterSnowOverlayWindow : Window
{
    public IntPtr Hwnd { get; private set; }

    public WinterSnowOverlayWindow()
    {
        InitializeComponent();
        SyncToPrimaryScreen();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Hwnd = new WindowInteropHelper(this).Handle;
        WinterDesktopNative.MakeClickThroughOverlay(Hwnd);
    }

    public (double Width, double Height, double TaskbarTopY, double DpiScale) SyncToPrimaryScreen()
    {
        double w = SystemParameters.PrimaryScreenWidth;
        double h = SystemParameters.PrimaryScreenHeight;
        double workBottom = SystemParameters.WorkArea.Bottom;
        double taskbarTop = (workBottom > h * 0.65 && workBottom <= h) ? workBottom : h - 44.0;

        Left = 0;
        Top = 0;
        Width = w;
        Height = h;

        double scale = 1.0;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
            scale = source.CompositionTarget.TransformToDevice.M11;

        return (w, h, taskbarTop, scale);
    }

    public void AttachRenderer(WinterSnowEngine engine, WinterDesktopSettings settings, BitmapSource? customSprite)
    {
        SnowRenderer.Attach(engine, settings, customSprite);
    }

    public void UpdateCustomSprite(BitmapSource? customSprite)
    {
        SnowRenderer.UpdateCustomSprite(customSprite);
    }

    public void RedrawFrame()
    {
        SnowRenderer.InvalidateVisual();
    }
}
