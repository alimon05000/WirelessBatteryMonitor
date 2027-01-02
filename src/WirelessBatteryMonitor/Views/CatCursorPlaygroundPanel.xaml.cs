using WirelessBatteryMonitor.Localization;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.Tools;
using WirelessBatteryMonitor.ViewModels;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace WirelessBatteryMonitor.Views;

public partial class CatCursorPlaygroundPanel : System.Windows.Controls.UserControl
{
    private readonly CatCursorEngine _previewEngine = new();
    private readonly PreviewStageCanvas _stageCanvas;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private double _lastSec;
    private bool _renderingHooked;
    private bool _showBones;

    // Interactive yarn ball + pointer inside the playground box!
    private double _catX = 180;
    private double _catY = 98;
    private double _targetX = 180;
    private double _targetY = 98;
    private double _yarnX = 320;
    private double _yarnY = 108;
    private double _yarnVx;
    private double _yarnVy;
    private bool _draggingYarn;
    private bool _stageLeftDown;
    private bool _stageRightDown;
    private bool _stageMiddleDown;
    private int _stageWheelDelta;

    public CatCursorPlaygroundPanel()
    {
        InitializeComponent();
        _stageCanvas = new PreviewStageCanvas(this);
        PreviewCanvasHost.Children.Add(_stageCanvas);

        IsVisibleChanged += OnVisibilityChanged;
        Loaded += (_, _) => UpdateRenderSubscription();
        Unloaded += (_, _) => DetachRender();
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateRenderSubscription();
    }

    private void UpdateRenderSubscription()
    {
        if (IsVisible && IsLoaded)
        {
            if (!_renderingHooked)
            {
                _renderingHooked = true;
                _lastSec = _clock.Elapsed.TotalSeconds;
                CompositionTarget.Rendering += OnRenderFrame;
            }
        }
        else
        {
            DetachRender();
        }
    }

    private void DetachRender()
    {
        if (_renderingHooked)
        {
            _renderingHooked = false;
            CompositionTarget.Rendering -= OnRenderFrame;
        }
    }

    private void OnRenderFrame(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _lastSec;
        if (dt < 0.015) return;
        _lastSec = now;

        double w = Math.Max(220, StageBorder.ActualWidth);
        double h = Math.Max(140, StageBorder.ActualHeight);

        // Smooth cat glide inside the playground
        double follow = 1.0 - Math.Exp(-dt * 12.0);
        _catX += (_targetX - _catX) * follow;
        _catY += (_targetY - _catY) * follow;
        _catX = Math.Clamp(_catX, 36, w - 36);
        _catY = Math.Clamp(_catY, 44, h - 26);

        // Yarn ball physics (bat it around with the cat or drag it!)
        if (_draggingYarn)
        {
            _yarnX = Math.Clamp(_targetX + 20, 22, w - 22);
            _yarnY = Math.Clamp(_targetY + 8, 36, h - 20);
            _yarnVx = 0;
            _yarnVy = 0;
        }
        else
        {
            double dx = _yarnX - _catX;
            double dy = _yarnY - _catY;
            double dist = double.Hypot(dx, dy);
            if (dist < 32 && dist > 0.5)
            {
                double push = (32 - dist) * 14.0;
                _yarnVx += (dx / dist) * push * dt * 8.0;
                _yarnVy += (dy / dist) * push * dt * 8.0;
            }

            _yarnX += _yarnVx * dt;
            _yarnY += _yarnVy * dt;
            double damp = Math.Exp(-dt * 3.8);
            _yarnVx *= damp;
            _yarnVy *= damp;

            if (_yarnX < 22) { _yarnX = 22; _yarnVx = Math.Abs(_yarnVx) * 0.7; }
            if (_yarnX > w - 22) { _yarnX = w - 22; _yarnVx = -Math.Abs(_yarnVx) * 0.7; }
            if (_yarnY < 36) { _yarnY = 36; _yarnVy = Math.Abs(_yarnVy) * 0.7; }
            if (_yarnY > h - 20) { _yarnY = h - 20; _yarnVy = -Math.Abs(_yarnVy) * 0.7; }
        }

        int wheel = Interlocked.Exchange(ref _stageWheelDelta, 0);
        var previewSettings = new CatCursorSettings
        {
            Enabled = true,
            ReactToShakes = true,
            SleepWhenIdle = true,
            MeowOnVolumeChange = true
        };

        _previewEngine.Update(dt, _catX, _catY, _stageLeftDown, _stageRightDown, _stageMiddleDown, wheel, false, previewSettings);
        _stageRightDown = false;
        _stageMiddleDown = false;

        StateBadgeText.Text = GetStateRussianLabel(_previewEngine.State);
        _stageCanvas.InvalidateVisual();
    }

    private void OnStageMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var p = e.GetPosition(StageBorder);
        _targetX = p.X;
        _targetY = p.Y;
    }

    private void OnStageMouseDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(StageBorder);
        _targetX = p.X;
        _targetY = p.Y;
        _stageLeftDown = true;
        if (double.Hypot(p.X - _yarnX, p.Y - _yarnY) < 28)
            _draggingYarn = true;
    }

    private void OnStageMouseUp(object sender, MouseButtonEventArgs e)
    {
        _stageLeftDown = false;
        _draggingYarn = false;
    }

    private void OnStageRightDown(object sender, MouseButtonEventArgs e)
    {
        _stageRightDown = true;
        e.Handled = true;
    }

    private void OnStageMouseAnyDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle)
        {
            _stageMiddleDown = true;
            e.Handled = true;
        }
    }

    private void OnStageMouseWheel(object sender, MouseWheelEventArgs e)
    {
        Interlocked.Add(ref _stageWheelDelta, e.Delta);
        e.Handled = true;
    }

    private void OnShowBonesToggled(object sender, RoutedEventArgs e)
    {
        _showBones = ShowBonesCheck.IsChecked == true;
        _stageCanvas.InvalidateVisual();
    }

    private void OnPreviewActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag &&
            Enum.TryParse<CatAnimationState>(tag, out var state))
        {
            _targetX = Math.Max(140, StageBorder.ActualWidth * 0.45);
            _targetY = Math.Max(85, StageBorder.ActualHeight * 0.56);
            _previewEngine.TriggerPreviewState(state, durationSec: 2.3);
        }
    }

    private CatCursorVariant CurrentVariant =>
        DataContext is MainViewModel vm ? vm.CatCursorVariant : CatCursorVariant.Black;

    private static string GetStateRussianLabel(CatAnimationState s) => s switch
    {
        CatAnimationState.Walk => UiText.Get("🐾 Идёт за курсором"),
        CatAnimationState.Run => UiText.Get("⚡ Бежит"),
        CatAnimationState.Sit => UiText.Get("🐱 Сидит и ждёт"),
        CatAnimationState.Sleep => UiText.Get("💤 Спит (Zzz)"),
        CatAnimationState.WakeUp => UiText.Get("🌅 Просыпается и потягивается"),
        CatAnimationState.LeftPaw => UiText.Get("👆 Удар левой лапкой (ЛКМ)"),
        CatAnimationState.RightPaw => UiText.Get("👉 Удар правой лапкой (ПКМ)"),
        CatAnimationState.BothPaws => UiText.Get("🙌 Прыжок обеими лапками (СКМ)"),
        CatAnimationState.DragStretch => UiText.Get("🧶 Перетаскивание"),
        CatAnimationState.Roll => UiText.Get("🎡 Кувырок при прокрутке"),
        CatAnimationState.Meow => UiText.Get("🔊 MEOW! (смена громкости)"),
        CatAnimationState.Purr => UiText.Get("💛 Мурчит от лёгкой тряски"),
        CatAnimationState.DizzyFlop => UiText.Get("💫 Головокружение от сильной тряски"),
        CatAnimationState.Loading => UiText.Get("⏳ Ожидание загрузки"),
        _ => UiText.Get("🐱 Песочница: поводите мышью, покликайте или покрутите колесо")
    };

    private sealed class PreviewStageCanvas(CatCursorPlaygroundPanel owner) : FrameworkElement
    {
        private static readonly SolidColorBrush YarnFill = Freeze(Color.FromRgb(0xE8, 0xAF, 0x35));
        private static readonly SolidColorBrush YarnShadow = Freeze(Color.FromArgb(0x35, 0x00, 0x00, 0x00));
        private static readonly Pen YarnStroke = new(Freeze(Color.FromRgb(0xB8, 0x7A, 0x16)), 1.5);

        protected override void OnRender(DrawingContext dc)
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            // Golden Yarn Ball ("Клубок") with trailing thread (EXACTLY like the video!)
            dc.DrawEllipse(YarnShadow, null, new Point(owner._yarnX, owner._yarnY + 11), 11, 3.8);
            var tail = new PathGeometry();
            tail.Figures.Add(new PathFigure(
                new Point(owner._yarnX + 8, owner._yarnY + 8),
                [new QuadraticBezierSegment(new Point(owner._yarnX + 18, owner._yarnY + 12), new Point(owner._yarnX + 26, owner._yarnY + 7), true)],
                false));
            dc.DrawGeometry(null, new Pen(YarnFill, 2.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, tail);

            dc.DrawEllipse(YarnFill, YarnStroke, new Point(owner._yarnX, owner._yarnY), 11.5, 11.5);
            dc.DrawLine(YarnStroke, new Point(owner._yarnX - 8, owner._yarnY - 4), new Point(owner._yarnX + 7, owner._yarnY + 5));
            dc.DrawLine(YarnStroke, new Point(owner._yarnX - 6, owner._yarnY + 5), new Point(owner._yarnX + 8, owner._yarnY - 4));
            dc.DrawLine(YarnStroke, new Point(owner._yarnX - 9, owner._yarnY), new Point(owner._yarnX + 9, owner._yarnY + 1));

            // Render live animated cat at 1.45x crisp zoom inside Playground
            CatCursorRenderer.DrawCat(
                dc,
                owner._catX,
                owner._catY,
                1.48,
                owner.CurrentVariant,
                owner._previewEngine,
                showBones: owner._showBones,
                dpiScale: dpi);
        }

        private static SolidColorBrush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }
}
