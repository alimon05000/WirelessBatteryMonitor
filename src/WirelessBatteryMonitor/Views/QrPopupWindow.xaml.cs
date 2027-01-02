using WirelessBatteryMonitor.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.Tools;

namespace WirelessBatteryMonitor.Views;

/// <summary>
/// Compact Windows 11 Fluent popup displaying a crisp scannable QR code for any highlighted link or text.
/// </summary>
public partial class QrPopupWindow : Window
{
    private BitmapSource? _currentQrBitmap;
    private string _normalizedPayload = string.Empty;

    public QrPopupWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        TaskbarNative.MakeToolWindow(hwnd);
    }

    public void ShowForPayload(string? rawPayload, int? screenX = null, int? screenY = null)
    {
        string best = QrCodeService.ExtractBestQrContent(rawPayload);
        PayloadBox.Text = best;
        UpdateQrVisual(best);

        if (!IsVisible)
            Show();

        PositionWindow(screenX, screenY);
        Activate();
        Topmost = true;
        Focus();
    }

    private void UpdateQrVisual(string raw)
    {
        _normalizedPayload = QrCodeService.NormalizePayload(raw);
        bool isUrl = QrCodeService.LooksLikeUrl(_normalizedPayload);

        SubtitleText.Text = isUrl
            ? UiText.Get("Наведите камеру телефона, чтобы открыть сайт")
            : UiText.Get("Наведите камеру телефона, чтобы считать текст");

        OpenLinkBtn.Visibility = isUrl ? Visibility.Visible : Visibility.Collapsed;
        StatusHintText.Visibility = Visibility.Collapsed;

        _currentQrBitmap = QrCodeService.GenerateQrBitmap(_normalizedPayload, pixelsPerModule: 12);
        if (_currentQrBitmap is not null)
        {
            QrImage.Source = _currentQrBitmap;
            QrImage.Visibility = Visibility.Visible;
            EmptyHintText.Visibility = Visibility.Collapsed;
        }
        else
        {
            QrImage.Source = null;
            QrImage.Visibility = Visibility.Collapsed;
            EmptyHintText.Visibility = Visibility.Visible;
        }
    }

    private void PositionWindow(int? screenX, int? screenY)
    {
        var wa = SystemParameters.WorkArea;
        double w = ActualWidth > 10 ? ActualWidth : Width;
        double h = ActualHeight > 10 ? ActualHeight : 380;

        if (screenX.HasValue && screenY.HasValue)
        {
            double scale = 1.0;
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget is not null)
                scale = source.CompositionTarget.TransformToDevice.M11;

            double dipX = screenX.Value / scale;
            double dipY = screenY.Value / scale;

            Left = Math.Clamp(dipX - w / 2.0, wa.Left + 10, Math.Max(wa.Left + 10, wa.Right - w - 10));
            Top = Math.Clamp(dipY - h / 2.0, wa.Top + 10, Math.Max(wa.Top + 10, wa.Bottom - h - 10));
        }
        else
        {
            Left = Math.Max(wa.Left + 12, wa.Right - w - 18);
            Top = Math.Max(wa.Top + 12, wa.Bottom - h - 18);
        }
    }

    private void OnPayloadTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateQrVisual(PayloadBox.Text);
    }

    private void OnCopyQrImageClick(object sender, RoutedEventArgs e)
    {
        if (_currentQrBitmap is null) return;
        try
        {
            System.Windows.Clipboard.SetImage(_currentQrBitmap);
            StatusHintText.Text = UiText.Get("QR-код скопирован в буфер обмена");
            StatusHintText.Visibility = Visibility.Visible;
        }
        catch { }
    }

    private void OnOpenLinkClick(object sender, RoutedEventArgs e)
    {
        if (QrCodeService.LooksLikeUrl(_normalizedPayload))
            UpdateService.OpenUrlInBrowser(_normalizedPayload);
    }

    private void OnHeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Hide();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();
}
