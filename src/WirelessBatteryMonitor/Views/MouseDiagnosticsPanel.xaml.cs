using WirelessBatteryMonitor.Localization;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace WirelessBatteryMonitor.Views;

public partial class MouseDiagnosticsPanel : System.Windows.Controls.UserControl
{
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private readonly Queue<double> _moveTimestampsMs = new();

    private double _lastUiRefreshMs;
    private int _peakHz;

    private int _totalClicks;
    private int _faultyDoubleClicks;
    private double _lastLeftClickMs = -1;
    private double _lastRightClickMs = -1;
    private double _lastMiddleClickMs = -1;

    public MouseDiagnosticsPanel()
    {
        InitializeComponent();
    }

    private void OnPadMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        double nowMs = _sw.Elapsed.TotalMilliseconds;
        _moveTimestampsMs.Enqueue(nowMs);

        // Keep sliding 500ms window for rock-solid Hz calculation
        while (_moveTimestampsMs.Count > 0 && nowMs - _moveTimestampsMs.Peek() > 500.0)
            _moveTimestampsMs.Dequeue();

        if (nowMs - _lastUiRefreshMs < 80.0)
            return;
        _lastUiRefreshMs = nowMs;

        int count = _moveTimestampsMs.Count;
        if (count < 4) return;

        double spanSec = Math.Max(0.05, (nowMs - _moveTimestampsMs.Peek()) / 1000.0);
        int hz = (int)Math.Round((count - 1) / spanSec);
        if (hz > _peakHz) _peakHz = hz;

        double avgMs = hz > 0 ? 1000.0 / hz : 0;
        CurrentHzText.Text = UiText.Format("{0} Гц", hz);
        PeakHzText.Text = UiText.Format("{0} Гц", _peakHz);
        AvgMsText.Text = avgMs > 0 ? UiText.Format("{0:0.0} мс", avgMs) : UiText.Get("— мс");
        PadStatusText.Text = UiText.Format("Активный замер: {0} Гц (пик {1} Гц)", hz, _peakHz);
    }

    private void OnPadMouseDown(object sender, MouseButtonEventArgs e)
    {
        double nowMs = _sw.Elapsed.TotalMilliseconds;
        _totalClicks++;

        double prevMs = -1;
        string btnName;
        switch (e.ChangedButton)
        {
            case MouseButton.Left:
                prevMs = _lastLeftClickMs;
                _lastLeftClickMs = nowMs;
                btnName = UiText.Get("ЛКМ");
                break;
            case MouseButton.Right:
                prevMs = _lastRightClickMs;
                _lastRightClickMs = nowMs;
                btnName = UiText.Get("ПКМ");
                break;
            case MouseButton.Middle:
                prevMs = _lastMiddleClickMs;
                _lastMiddleClickMs = nowMs;
                btnName = UiText.Get("СКМ");
                break;
            default:
                btnName = e.ChangedButton.ToString();
                break;
        }

        string deltaText = "—";
        if (prevMs > 0)
        {
            double delta = nowMs - prevMs;
            deltaText = UiText.Format("{0:0} мс", delta);
            if (delta < 80.0)
            {
                _faultyDoubleClicks++;
                DoubleClickFaultText.Text = UiText.Format("{0} (дребезг!)", _faultyDoubleClicks);
                DoubleClickFaultText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BatteryRedBrush");
            }
        }

        ClickDetailText.Text = UiText.Format("Кликов: {0} ({1}) · Интервал: {2}", _totalClicks, btnName, deltaText);
        e.Handled = true;
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        _moveTimestampsMs.Clear();
        _peakHz = 0;
        _totalClicks = 0;
        _faultyDoubleClicks = 0;
        _lastLeftClickMs = -1;
        _lastRightClickMs = -1;
        _lastMiddleClickMs = -1;

        CurrentHzText.Text = UiText.Get("0 Гц");
        PeakHzText.Text = UiText.Get("0 Гц");
        AvgMsText.Text = UiText.Get("— мс");
        DoubleClickFaultText.Text = UiText.Get("0 (норма)");
        DoubleClickFaultText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BatteryGreenBrush");
        PadStatusText.Text = UiText.Get("Двигайте мышью здесь для замера Гц · Кликайте ЛКМ / ПКМ / СКМ для проверки микриков");
        ClickDetailText.Text = UiText.Get("Кликов: 0 · Последний интервал: —");
    }
}
