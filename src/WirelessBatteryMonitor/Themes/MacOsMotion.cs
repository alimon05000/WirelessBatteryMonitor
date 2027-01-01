using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WirelessBatteryMonitor.Services.Tools;
using Point = System.Windows.Point;

namespace WirelessBatteryMonitor.Themes;

/// <summary>
/// Authentic macOS / MacBook spring physics &amp; tactile micro-interaction attached behaviors:
/// - PressSpring: smooth hover micro-scale + crisp 0.955 press compression + BackEase spring rebound + optional Force-Touch micro-tap
/// - HoverLift: macOS card elevation (subtle -3px vertical lift + 1.012 scale on hover)
/// - SidebarItemSpring: subtle horizontal nudge + spring squeeze for sidebar navigation pills
/// - SwitchHaptic: plays subtle Force-Touch toggle tick on switch click
/// - PlaySectionEntrance: silky Sequoia-style spring page reveal on view navigation
/// </summary>
public static class MacOsMotion
{
    public static bool AnimationsEnabled { get; set; } = true;

    public static readonly DependencyProperty DockIconStateProperty =
        DependencyProperty.RegisterAttached(
            "DockIconState",
            typeof(DockIconState),
            typeof(MacOsMotion),
            new PropertyMetadata(DockIconState.Resting, OnDockIconStateChanged));

    public static DockIconState GetDockIconState(DependencyObject obj) =>
        (DockIconState)obj.GetValue(DockIconStateProperty);

    public static void SetDockIconState(DependencyObject obj, DockIconState value) =>
        obj.SetValue(DockIconStateProperty, value);

    private static void OnDockIconStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement icon) return;
        if ((DockIconState)e.NewValue == DockIconState.Pressed)
            TactileFeedbackPlayer.PlayTap();

        var (scale, translate) = EnsureTransforms(icon);
        if (!AnimationsEnabled || !SystemParameters.ClientAreaAnimation)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            return;
        }

        // Move only the icon so the pointer target and label remain stationary.
        var (size, offset, duration) = (DockIconState)e.NewValue switch
        {
            DockIconState.Highlighted => (1.14, -2.0, 210),
            DockIconState.Pressed => (0.90, 0.5, 75),
            _ => (1.0, 0.0, 190)
        };

        IEasingFunction ease = (DockIconState)e.OldValue == DockIconState.Pressed
            ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.48 }
            : new CubicEase { EasingMode = EasingMode.EaseOut };
        AnimateScale(scale, size, duration, ease);
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offset, TimeSpan.FromMilliseconds(duration))
        {
            EasingFunction = ease
        });
    }

    public static readonly DependencyProperty PressSpringProperty =
        DependencyProperty.RegisterAttached(
            "PressSpring",
            typeof(bool),
            typeof(MacOsMotion),
            new PropertyMetadata(false, OnPressSpringChanged));

    public static readonly DependencyProperty HoverLiftProperty =
        DependencyProperty.RegisterAttached(
            "HoverLift",
            typeof(bool),
            typeof(MacOsMotion),
            new PropertyMetadata(false, OnHoverLiftChanged));

    public static readonly DependencyProperty SidebarItemSpringProperty =
        DependencyProperty.RegisterAttached(
            "SidebarItemSpring",
            typeof(bool),
            typeof(MacOsMotion),
            new PropertyMetadata(false, OnSidebarItemSpringChanged));

    public static readonly DependencyProperty SwitchHapticProperty =
        DependencyProperty.RegisterAttached(
            "SwitchHaptic",
            typeof(bool),
            typeof(MacOsMotion),
            new PropertyMetadata(false, OnSwitchHapticChanged));

    public static bool GetPressSpring(DependencyObject obj) => (bool)obj.GetValue(PressSpringProperty);
    public static void SetPressSpring(DependencyObject obj, bool value) => obj.SetValue(PressSpringProperty, value);

    public static bool GetHoverLift(DependencyObject obj) => (bool)obj.GetValue(HoverLiftProperty);
    public static void SetHoverLift(DependencyObject obj, bool value) => obj.SetValue(HoverLiftProperty, value);

    public static bool GetSidebarItemSpring(DependencyObject obj) => (bool)obj.GetValue(SidebarItemSpringProperty);
    public static void SetSidebarItemSpring(DependencyObject obj, bool value) => obj.SetValue(SidebarItemSpringProperty, value);

    public static bool GetSwitchHaptic(DependencyObject obj) => (bool)obj.GetValue(SwitchHapticProperty);
    public static void SetSwitchHaptic(DependencyObject obj, bool value) => obj.SetValue(SwitchHapticProperty, value);

    // === 1. PressSpring (Buttons, Pills, Swatches, Icon Buttons) ===
    private static void OnPressSpringChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;

        el.MouseEnter -= OnSpringMouseEnter;
        el.MouseLeave -= OnSpringMouseLeave;
        el.PreviewMouseLeftButtonDown -= OnSpringMouseDown;
        el.PreviewMouseLeftButtonUp -= OnSpringMouseUp;

        if ((bool)e.NewValue)
        {
            el.MouseEnter += OnSpringMouseEnter;
            el.MouseLeave += OnSpringMouseLeave;
            el.PreviewMouseLeftButtonDown += OnSpringMouseDown;
            el.PreviewMouseLeftButtonUp += OnSpringMouseUp;
        }
    }

    private static void OnSpringMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!AnimationsEnabled || sender is not FrameworkElement el || !el.IsEnabled) return;
        var (scale, _) = EnsureTransforms(el);
        AnimateScale(scale, 1.025, 145, new CubicEase { EasingMode = EasingMode.EaseOut });
    }

    private static void OnSpringMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        var (scale, _) = EnsureTransforms(el);
        AnimateScale(scale, 1.0, AnimationsEnabled ? 180 : 1, new CubicEase { EasingMode = EasingMode.EaseOut });
    }

    private static void OnSpringMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement el || !el.IsEnabled) return;
        TactileFeedbackPlayer.PlayTap();
        if (!AnimationsEnabled) return;
        var (scale, _) = EnsureTransforms(el);
        AnimateScale(scale, 0.952, 65, new CubicEase { EasingMode = EasingMode.EaseOut });
    }

    private static void OnSpringMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!AnimationsEnabled || sender is not FrameworkElement el) return;
        var (scale, _) = EnsureTransforms(el);
        double target = el.IsMouseOver ? 1.025 : 1.0;
        AnimateScale(scale, target, 270, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 });
    }

    // === 2. HoverLift (Device Cards, Theme Swatch Cards, Feature Tiles) ===
    private static void OnHoverLiftChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;

        el.MouseEnter -= OnLiftMouseEnter;
        el.MouseLeave -= OnLiftMouseLeave;

        if ((bool)e.NewValue)
        {
            el.MouseEnter += OnLiftMouseEnter;
            el.MouseLeave += OnLiftMouseLeave;
        }
    }

    private static void OnLiftMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!AnimationsEnabled || sender is not FrameworkElement el) return;
        var (scale, translate) = EnsureTransforms(el);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        AnimateScale(scale, 1.012, 180, ease);
        AnimateTranslate(translate, 0, -2.5, 180, ease);
    }

    private static void OnLiftMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        var (scale, translate) = EnsureTransforms(el);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        int ms = AnimationsEnabled ? 220 : 1;
        AnimateScale(scale, 1.0, ms, ease);
        AnimateTranslate(translate, 0, 0, ms, ease);
    }

    // === 3. SidebarItemSpring (macOS Sidebar Pills) ===
    private static void OnSidebarItemSpringChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;

        el.MouseEnter -= OnSidebarMouseEnter;
        el.MouseLeave -= OnSidebarMouseLeave;
        el.PreviewMouseLeftButtonDown -= OnSidebarMouseDown;
        el.PreviewMouseLeftButtonUp -= OnSidebarMouseUp;

        if ((bool)e.NewValue)
        {
            el.MouseEnter += OnSidebarMouseEnter;
            el.MouseLeave += OnSidebarMouseLeave;
            el.PreviewMouseLeftButtonDown += OnSidebarMouseDown;
            el.PreviewMouseLeftButtonUp += OnSidebarMouseUp;
        }
    }

    private static void OnSidebarMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!AnimationsEnabled || sender is not FrameworkElement el) return;
        var (scale, translate) = EnsureTransforms(el);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        AnimateScale(scale, 1.014, 150, ease);
        AnimateTranslate(translate, 3.0, 0, 160, ease);
    }

    private static void OnSidebarMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        var (scale, translate) = EnsureTransforms(el);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        int ms = AnimationsEnabled ? 190 : 1;
        AnimateScale(scale, 1.0, ms, ease);
        AnimateTranslate(translate, 0, 0, ms, ease);
    }

    private static void OnSidebarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        TactileFeedbackPlayer.PlayTap();
        if (!AnimationsEnabled) return;
        var (scale, _) = EnsureTransforms(el);
        AnimateScale(scale, 0.968, 60, new CubicEase { EasingMode = EasingMode.EaseOut });
    }

    private static void OnSidebarMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!AnimationsEnabled || sender is not FrameworkElement el) return;
        var (scale, _) = EnsureTransforms(el);
        AnimateScale(scale, el.IsMouseOver ? 1.014 : 1.0, 240, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 });
    }

    // === 4. SwitchHaptic (Apple Toggle Switches) ===
    private static void OnSwitchHapticChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.Primitives.ToggleButton tb) return;
        tb.Click -= OnToggleClicked;
        if ((bool)e.NewValue)
            tb.Click += OnToggleClicked;
    }

    private static void OnToggleClicked(object sender, RoutedEventArgs e)
    {
        TactileFeedbackPlayer.PlaySwitch();
    }

    // === 5. Silky macOS Sequoia Section Entrance Transition ===
    public static void PlaySectionEntrance(FrameworkElement? panel)
    {
        if (panel is null) return;
        var (_, translate) = EnsureTransforms(panel);
        if (!AnimationsEnabled || !SystemParameters.ClientAreaAnimation)
        {
            panel.BeginAnimation(UIElement.OpacityProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            return;
        }

        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        panel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.65, 1.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop
        });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6.0, 0.0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop
        });
    }

    private static (ScaleTransform Scale, TranslateTransform Translate) EnsureTransforms(FrameworkElement el)
    {
        el.RenderTransformOrigin = new Point(0.5, 0.5);

        if (el.RenderTransform is TransformGroup group &&
            group.Children.Count >= 2 &&
            group.Children[0] is ScaleTransform existingScale &&
            group.Children[1] is TranslateTransform existingTranslate &&
            !group.IsFrozen)
        {
            return (existingScale, existingTranslate);
        }

        var scale = new ScaleTransform(1.0, 1.0);
        var translate = new TranslateTransform(0.0, 0.0);
        var tg = new TransformGroup();
        tg.Children.Add(scale);
        tg.Children.Add(translate);
        el.RenderTransform = tg;
        return (scale, translate);
    }

    private static void AnimateScale(ScaleTransform st, double to, int durationMs, IEasingFunction ease)
    {
        var dur = TimeSpan.FromMilliseconds(durationMs);
        st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, dur) { EasingFunction = ease });
        st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(to, dur) { EasingFunction = ease });
    }

    private static void AnimateTranslate(TranslateTransform tt, double toX, double toY, int durationMs, IEasingFunction ease)
    {
        var dur = TimeSpan.FromMilliseconds(durationMs);
        tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(toX, dur) { EasingFunction = ease });
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(toY, dur) { EasingFunction = ease });
    }
}

public enum DockIconState
{
    Resting,
    Highlighted,
    Pressed
}
