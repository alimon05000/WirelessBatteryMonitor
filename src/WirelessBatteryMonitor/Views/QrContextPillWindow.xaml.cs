using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Tiny, non-focus-stealing Windows 11 Fluent button ("Сделать в QR-код") that floats cleanly
/// right above the cursor when the user right-clicks a selected link or text in any application.
/// </summary>
public partial class QrContextPillWindow : Window
{
    private readonly DispatcherTimer _autoHideTimer;
    private IntPtr _hwnd;
    private string? _preCapturedText;
    private int _originScreenX;
    private int _originScreenY;

    public event EventHandler<(int ScreenX, int ScreenY, string? PreCapturedText)>? QrActionClicked;

    public QrContextPillWindow()
    {
        InitializeComponent();

        _autoHideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5.5)
        };
        _autoHideTimer.Tick += (_, _) => HidePill();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        TaskbarNative.MakeToolWindowNoActivate(_hwnd);
    }

    public void ShowNearCursor(int screenX, int screenY, string? preCapturedText)
    {
        _originScreenX = screenX;
        _originScreenY = screenY;
        _preCapturedText = preCapturedText;

        if (!IsVisible)
            Show();

        PositionNearPoint(screenX, screenY);

        if (_hwnd != IntPtr.Zero)
        {
            TaskbarNative.SetWindowPos(
                _hwnd,
                TaskbarNative.HWND_TOPMOST,
                0, 0, 0, 0,
                TaskbarNative.SWP_NOMOVE | TaskbarNative.SWP_NOSIZE | TaskbarNative.SWP_NOACTIVATE);
        }

        _autoHideTimer.Stop();
        _autoHideTimer.Start();
    }

    public void HidePill()
    {
        _autoHideTimer.Stop();
        if (IsVisible)
            Hide();
    }

    public bool ContainsScreenPoint(int screenX, int screenY)
    {
        if (!IsVisible || _hwnd == IntPtr.Zero)
            return false;

        if (!TaskbarNative.GetWindowRect(_hwnd, out var rect))
            return false;

        return screenX >= rect.Left && screenX <= rect.Right &&
               screenY >= rect.Top && screenY <= rect.Bottom;
    }

    private void PositionNearPoint(int screenX, int screenY)
    {
        double scale = 1.0;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
            scale = source.CompositionTarget.TransformToDevice.M11;

        double dipX = screenX / scale;
        double dipY = screenY / scale;
        double w = ActualWidth > 10 ? ActualWidth : 165;
        double h = ActualHeight > 10 ? ActualHeight : 44;

        var wa = SystemParameters.WorkArea;
        // Float neatly just above the cursor so it never covers the target app's native context menu
        double desiredLeft = dipX + 6;
        double desiredTop = dipY - h - 6;
        if (desiredTop < wa.Top + 4)
            desiredTop = dipY + 14;

        Left = Math.Clamp(desiredLeft, wa.Left + 4, Math.Max(wa.Left + 4, wa.Right - w - 4));
        Top = Math.Clamp(desiredTop, wa.Top + 4, Math.Max(wa.Top + 4, wa.Bottom - h - 4));
    }

    private void OnPillMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var payload = (_originScreenX, _originScreenY, _preCapturedText);
        HidePill();
        QrActionClicked?.Invoke(this, payload);
    }
}
