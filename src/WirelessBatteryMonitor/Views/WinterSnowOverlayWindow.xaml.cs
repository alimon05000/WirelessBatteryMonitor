using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Winter;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace WirelessBatteryMonitor.Views;

public partial class WinterSnowOverlayWindow : Window
{
    private static readonly SolidColorBrush InteractiveHitBrush = CreateHitBrush();

    private WinterSnowEngine? _engine;
    private bool _interactiveMode;
    private bool _draggingSnowball;
    private Point _lastDragPos;

    public IntPtr Hwnd { get; private set; }

    public event EventHandler? ExitSnowballModeRequested;

    public WinterSnowOverlayWindow()
    {
        InitializeComponent();
        SyncToPrimaryScreen();

        MouseLeftButtonDown += OnOverlayMouseLeftButtonDown;
        MouseMove += OnOverlayMouseMove;
        MouseLeftButtonUp += OnOverlayMouseLeftButtonUp;
        MouseRightButtonDown += (_, _) =>
        {
            if (_interactiveMode) ExitSnowballModeRequested?.Invoke(this, EventArgs.Empty);
        };
        PreviewKeyDown += OnOverlayPreviewKeyDown;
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
        _engine = engine;
        SnowRenderer.Attach(engine, settings, customSprite);
    }

    public void UpdateCustomSprite(BitmapSource? customSprite)
    {
        SnowRenderer.UpdateCustomSprite(customSprite);
    }

    public void SetInteractiveSnowballMode(bool enabled)
    {
        if (_interactiveMode == enabled)
            return;

        _interactiveMode = enabled;
        if (enabled)
        {
            IsHitTestVisible = true;
            Background = InteractiveHitBrush;
            Cursor = Cursors.Hand;
            if (Hwnd != IntPtr.Zero)
                WinterDesktopNative.SetOverlayClickThrough(Hwnd, clickThrough: false);
            Activate();
            Focus();
        }
        else
        {
            if (_draggingSnowball)
            {
                _draggingSnowball = false;
                ReleaseMouseCapture();
                _engine?.CancelSnowballDrag();
            }
            Background = Brushes.Transparent;
            IsHitTestVisible = false;
            Cursor = Cursors.Arrow;
            if (Hwnd != IntPtr.Zero)
                WinterDesktopNative.SetOverlayClickThrough(Hwnd, clickThrough: true);
        }
    }

    public void RedrawFrame()
    {
        SnowRenderer.InvalidateVisual();
    }

    private void OnOverlayMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_interactiveMode || _engine is null) return;

        var p = e.GetPosition(this);
        _lastDragPos = p;
        _draggingSnowball = true;
        CaptureMouse();
        _engine.BeginSnowballDrag(p.X, p.Y);
        SnowRenderer.InvalidateVisual();
        e.Handled = true;
    }

    private void OnOverlayMouseMove(object sender, MouseEventArgs e)
    {
        if (!_interactiveMode || !_draggingSnowball || _engine is null) return;

        var p = e.GetPosition(this);
        double dx = p.X - _lastDragPos.X;
        double dy = p.Y - _lastDragPos.Y;
        _lastDragPos = p;
        _engine.UpdateSnowballDrag(p.X, p.Y, dx, dy);
        SnowRenderer.InvalidateVisual();
    }

    private void OnOverlayMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_interactiveMode || !_draggingSnowball || _engine is null) return;

        var p = e.GetPosition(this);
        _draggingSnowball = false;
        ReleaseMouseCapture();
        _engine.ReleaseSnowballDrag(p.X, p.Y);
        SnowRenderer.InvalidateVisual();
        e.Handled = true;
    }

    private void OnOverlayPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_interactiveMode && e.Key == Key.Escape)
        {
            ExitSnowballModeRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }

    private static SolidColorBrush CreateHitBrush()
    {
        var b = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        b.Freeze();
        return b;
    }
}
