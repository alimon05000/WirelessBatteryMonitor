using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace WirelessBatteryMonitor.Views;

public partial class WinterToolbarWindow : Window
{
    private static readonly SolidColorBrush ActiveBg = FreezeBrush(Color.FromArgb(220, 44, 152, 238));
    private static readonly SolidColorBrush ActiveBorder = FreezeBrush(Color.FromArgb(200, 140, 214, 255));
    private static readonly SolidColorBrush SnowballActiveBg = FreezeBrush(Color.FromArgb(230, 16, 168, 134));
    private static readonly SolidColorBrush SnowballActiveBorder = FreezeBrush(Color.FromArgb(210, 110, 245, 206));
    private static readonly SolidColorBrush InactiveFg = FreezeBrush(Color.FromRgb(234, 242, 255));

    private bool _positionedOnce;
    public IntPtr Hwnd { get; private set; }

    public event EventHandler<WinterCursorTool>? ToolSelected;
    public event EventHandler? ClearAllRequested;
    public event EventHandler? SnowplowRequested;
    public event EventHandler? HideToolbarRequested;

    public WinterToolbarWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => PositionDefaultIfNeeded();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Hwnd = new WindowInteropHelper(this).Handle;
        TaskbarNative.MakeToolWindowNoActivate(Hwnd);
    }

    public void PositionDefaultIfNeeded()
    {
        if (_positionedOnce) return;
        _positionedOnce = true;

        var work = SystemParameters.WorkArea;
        Left = Math.Max(12, work.Right - ActualWidth - 18);
        Top = Math.Max(12, work.Bottom - ActualHeight - 58);
    }

    public void UpdateActiveTool(WinterCursorTool tool)
    {
        ApplyButtonHighlight(MittenBtn, tool == WinterCursorTool.Mitten, isSnowball: false);
        ApplyButtonHighlight(SnowballBtn, tool == WinterCursorTool.Snowball, isSnowball: true);
        ApplyButtonHighlight(ShovelBtn, tool == WinterCursorTool.Shovel, isSnowball: false);
    }

    private static void ApplyButtonHighlight(System.Windows.Controls.Button btn, bool active, bool isSnowball)
    {
        if (active)
        {
            btn.Background = isSnowball ? SnowballActiveBg : ActiveBg;
            btn.BorderBrush = isSnowball ? SnowballActiveBorder : ActiveBorder;
            btn.Foreground = Brushes.White;
        }
        else
        {
            btn.Background = Brushes.Transparent;
            btn.BorderBrush = Brushes.Transparent;
            btn.Foreground = InactiveFg;
        }
    }

    private void OnGripMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            try { DragMove(); } catch { }
        }
    }

    private void OnMittenClick(object sender, RoutedEventArgs e) => ToolSelected?.Invoke(this, WinterCursorTool.Mitten);
    private void OnSnowballClick(object sender, RoutedEventArgs e) => ToolSelected?.Invoke(this, WinterCursorTool.Snowball);
    private void OnShovelClick(object sender, RoutedEventArgs e) => ToolSelected?.Invoke(this, WinterCursorTool.Shovel);
    private void OnClearAllClick(object sender, RoutedEventArgs e) => ClearAllRequested?.Invoke(this, EventArgs.Empty);
    private void OnPlowClick(object sender, RoutedEventArgs e) => SnowplowRequested?.Invoke(this, EventArgs.Empty);
    private void OnHideClick(object sender, RoutedEventArgs e) => HideToolbarRequested?.Invoke(this, EventArgs.Empty);

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
