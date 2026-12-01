using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using QRCoder;

namespace WirelessBatteryMonitor.Services.Tools;

/// <summary>
/// Generates crisp ISO/IEC 18004 QR codes for URLs and text snippets using QRCoder,
/// with smart URL detection and normalization so phone cameras open links immediately.
/// </summary>
public static class QrCodeService
{
    private static readonly Regex BareDomainRegex = new(
        @"^(?:www\.)?[a-zA-Z0-9](?:[a-zA-Z0-9\-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9\-]+)*\.(?:com|ru|org|net|io|gg|me|tv|dev|app|ai|by|ua|kz|su|рф|info|pro|xyz|co|uk|de|fr|jp|cn|edu|gov)(?::\d{1,5})?(?:[/?#][^\s]*)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UrlInsideTextRegex = new(
        @"(https?://[^\s<>""'\)\]]+|(?:www\.)?[a-zA-Z0-9\-]+(?:\.[a-zA-Z0-9\-]+)*\.(?:com|ru|org|net|io|gg|me|tv|dev|app|ai|by|ua|kz|su|info|pro|xyz)(?:/[^\s<>""'\)\]]*)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool LooksLikeUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string t = raw.Trim();
        if (t.Length > 2048 || t.Contains('\n') || t.Contains('\r'))
            return false;

        if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("tg://", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            return !t.Contains(' ');
        }

        return !t.Contains(' ') && BareDomainRegex.IsMatch(t);
    }

    public static string NormalizePayload(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string trimmed = raw.Trim();

        // If user selected a full URL without scheme (e.g. "youtube.com/watch?v=..."),
        // prepend https:// so mobile camera scanners immediately offer "Open link".
        if (!trimmed.Contains("://", StringComparison.Ordinal) &&
            !trimmed.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) &&
            BareDomainRegex.IsMatch(trimmed))
        {
            return "https://" + trimmed;
        }

        return trimmed;
    }

    /// <summary>
    /// Extracts the first URL from a text snippet if present; otherwise returns the trimmed text.
    /// </summary>
    public static string ExtractBestQrContent(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string trimmed = raw.Trim();
        if (LooksLikeUrl(trimmed))
            return NormalizePayload(trimmed);

        var m = UrlInsideTextRegex.Match(trimmed);
        if (m.Success && trimmed.Length <= 400)
            return NormalizePayload(m.Value);

        return trimmed.Length > 1500 ? trimmed[..1500] : trimmed;
    }

    public static byte[]? GenerateQrPngBytes(string? payload, int pixelsPerModule = 12)
    {
        string normalized = NormalizePayload(payload);
        if (string.IsNullOrWhiteSpace(normalized))
            return null;

        if (normalized.Length > 1800)
            normalized = normalized[..1800];

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(normalized, QRCodeGenerator.ECCLevel.M);
        using var pngQr = new PngByteQRCode(data);
        return pngQr.GetGraphic(
            pixelsPerModule: Math.Clamp(pixelsPerModule, 4, 24),
            darkColorRgba: [15, 23, 42, 255],
            lightColorRgba: [255, 255, 255, 255],
            drawQuietZones: true);
    }

    public static BitmapSource? GenerateQrBitmap(string? payload, int pixelsPerModule = 12)
    {
        var bytes = GenerateQrPngBytes(payload, pixelsPerModule);
        if (bytes is null || bytes.Length == 0)
            return null;

        using var ms = new MemoryStream(bytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
