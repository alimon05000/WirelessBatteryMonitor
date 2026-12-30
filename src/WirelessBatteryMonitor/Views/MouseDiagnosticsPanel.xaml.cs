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
        CurrentHzText.Text = $"{hz} Гц";
        PeakHzText.Text = $"{_peakHz} Гц";
        AvgMsText.Text = avgMs > 0 ? $"{avgMs:0.0} мс" : "— мс";
        PadStatusText.Text = $"Активный замер: {hz} Гц (пик {_peakHz} Гц)";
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
                btnName = "ЛКМ";
                break;
            case MouseButton.Right:
                prevMs = _lastRightClickMs;
                _lastRightClickMs = nowMs;
                btnName = "ПКМ";
                break;
            case MouseButton.Middle:
                prevMs = _lastMiddleClickMs;
                _lastMiddleClickMs = nowMs;
                btnName = "СКМ";
                break;
            default:
                btnName = e.ChangedButton.ToString();
                break;
        }

        string deltaText = "—";
        if (prevMs > 0)
        {
            double delta = nowMs - prevMs;
            deltaText = $"{delta:0} мс";
            if (delta < 80.0)
            {
                _faultyDoubleClicks++;
                DoubleClickFaultText.Text = $"{_faultyDoubleClicks} (дребезг!)";
                DoubleClickFaultText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BatteryRedBrush");
            }
        }

        ClickDetailText.Text = $"Кликов: {_totalClicks} ({btnName}) · Интервал: {deltaText}";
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

        CurrentHzText.Text = "0 Гц";
        PeakHzText.Text = "0 Гц";
        AvgMsText.Text = "— мс";
        DoubleClickFaultText.Text = "0 (норма)";
        DoubleClickFaultText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BatteryGreenBrush");
        PadStatusText.Text = "Двигайте мышью здесь для замера Гц · Кликайте ЛКМ / ПКМ / СКМ для проверки микриков";
        ClickDetailText.Text = "Кликов: 0 · Последний интервал: —";
    }
}
