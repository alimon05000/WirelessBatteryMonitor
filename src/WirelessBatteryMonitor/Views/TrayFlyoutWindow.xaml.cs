using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Themes;
using WirelessBatteryMonitor.ViewModels;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Taskbar flyout for wireless devices and audio controls.
/// </summary>
public partial class TrayFlyoutWindow : Window
{
    private readonly MainViewModel _viewModel;
    private DateTimeOffset _lastDeactivated = DateTimeOffset.MinValue;

    public event EventHandler? OpenMainWindowRequested;
    public event EventHandler? OpenAudioCenterRequested;
    public event EventHandler? OpenSettingsRequested;

    public TrayFlyoutWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        SizeChanged += (_, _) =>
        {
            if (IsVisible) PositionNearTaskbar();
        };

        IsVisibleChanged += (_, _) => _viewModel.SetFlyoutVisible(IsVisible);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += (_, _) => _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        TaskbarNative.MakeToolWindow(hwnd);
    }

    public void Toggle(bool openAudioTab = false)
    {
        if (IsVisible)
        {
            // If already visible on the other tab, switch smoothly instead of closing
            if (openAudioTab != _viewModel.IsFlyoutAudioTab)
            {
                SelectTab(openAudioTab);
                Activate();
                return;
            }

            Hide();
            return;
        }

        // Prevent immediate reopen when the user clicked the tray icon to dismiss the open flyout
        if ((DateTimeOffset.UtcNow - _lastDeactivated).TotalMilliseconds < 240)
            return;

        ShowAnimated(openAudioTab);
    }

    public void ShowAnimated(bool openAudioTab = false)
    {
        SelectTab(openAudioTab);

        bool animate = MacOsMotion.AnimationsEnabled && SystemParameters.ClientAreaAnimation;
        BeginAnimation(OpacityProperty, null);
        SlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        Opacity = animate ? 0 : 1;

        PositionNearTaskbar();
        Show();
        Activate();
        PositionNearTaskbar();

        Opacity = 1;
        if (!animate) return;

        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop
        });
        SlideTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(230))
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop
        });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsFlyoutAudioTab) && IsVisible)
            MacOsMotion.PlaySectionEntrance(_viewModel.IsFlyoutAudioTab ? AudioContent : DevicesContent);
    }

    private void SelectTab(bool openAudioTab)
    {
        if (openAudioTab)
        {
            _viewModel.IsFlyoutAudioTab = true;
            _viewModel.AudioCenter?.RefreshNow();
        }
        else
        {
            _viewModel.IsFlyoutDevicesTab = true;
        }
    }

    private void PositionNearTaskbar()
    {
        var workArea = SystemParameters.WorkArea;
        double w = ActualWidth > 10 ? ActualWidth : Width;
        double h = ActualHeight > 10 ? ActualHeight : 320;

        Left = Math.Max(workArea.Left + 8, workArea.Right - w - 4);
        Top = Math.Max(workArea.Top + 8, workArea.Bottom - h - 4);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _lastDeactivated = DateTimeOffset.UtcNow;
        if (IsVisible) Hide();
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Hide();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsFlyoutAudioTab)
            _viewModel.AudioCenter?.RefreshAudioCommand.Execute(null);
        else
            _viewModel.RefreshCommand.Execute(null);
    }

    private void OnOpenMainWindowClick(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenMainWindowRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnOpenAudioCenterClick(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenAudioCenterRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();
}
