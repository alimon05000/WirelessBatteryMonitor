using Microsoft.Toolkit.Uwp.Notifications;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services;

/// <summary>
/// Sends real Windows 10/11 Toast Notifications for low battery, critical battery,
/// device connection, and device disconnection, with anti-spam hysteresis and fallback to system tray balloons.
/// </summary>
public sealed class NotificationService : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly NotificationPolicy _policy = new();
    private readonly Action<string, string, bool>? _fallbackBalloon;
    private string? _lastNotifiedUpdateTag;
    private bool _disposed;

    public NotificationService(SettingsService settingsService, Action<string, string, bool>? fallbackBalloon = null)
    {
        _settingsService = settingsService;
        _fallbackBalloon = fallbackBalloon;
    }

    public void ProcessDeviceReadings(IReadOnlyList<WirelessDevice> devices)
    {
        if (_disposed) return;

        var settings = _settingsService.Current;
        if (!settings.NotificationsEnabled)
            return;

        foreach (var device in devices)
        {
            var alert = _policy.EvaluateBattery(device, settings);
            if (alert == BatteryAlertKind.Critical && device.BatteryPercent.HasValue)
            {
                ShowToast(
                    $"Критический заряд: {device.Name}",
                    $"{device.DeviceType.ToEmoji()} Осталось {device.BatteryPercent.Value}%. Подключите устройство к зарядке.",
                    isWarning: true);
            }
            else if (alert == BatteryAlertKind.Low && device.BatteryPercent.HasValue)
            {
                ShowToast(
                    $"Низкий заряд: {device.Name}",
                    $"{device.DeviceType.ToEmoji()} Заряд снизился до {device.BatteryPercent.Value}%.",
                    isWarning: true);
            }
        }
    }

    public void NotifyDeviceConnected(WirelessDevice device)
    {
        if (_disposed) return;
        var settings = _settingsService.Current;
        if (!settings.NotificationsEnabled || !settings.NotifyOnDeviceConnected)
            return;

        string detail = device.BatteryPercent.HasValue
            ? $"Заряд батареи: {device.BatteryPercent.Value}%"
            : "Уровень заряда определяется или не поддерживается устройством";

        ShowToast(
            $"Подключено: {device.Name}",
            $"{device.DeviceType.ToEmoji()} {device.DeviceType.ToRussianLabel()} • {detail}",
            isWarning: false);
    }

    public void NotifyDeviceDisconnected(WirelessDevice device)
    {
        if (_disposed) return;
        var settings = _settingsService.Current;
        if (!settings.NotificationsEnabled || !settings.NotifyOnDeviceDisconnected)
            return;

        ShowToast(
            $"Отключено: {device.Name}",
            $"{device.DeviceType.ToEmoji()} Устройство отключилось от компьютера.",
            isWarning: false);
    }

    public void NotifyUpdateAvailable(UpdateReleaseInfo release)
    {
        if (_disposed) return;
        if (!_settingsService.Current.NotificationsEnabled)
            return;

        if (string.Equals(_lastNotifiedUpdateTag, release.TagName, StringComparison.OrdinalIgnoreCase))
            return;

        _lastNotifiedUpdateTag = release.TagName;
        string summary = ExtractShortWhatsNew(release.ReleaseNotes);
        string body = string.IsNullOrWhiteSpace(summary)
            ? "Откройте Wireless Battery Monitor, чтобы обновить приложение в один клик."
            : $"Что нового: {summary}";

        ShowToast(
            $"Доступно обновление v{release.Version.ToString(3)}",
            body,
            isWarning: false);
    }

    public void NotifyPostUpdateWhatsNew(string versionDisplay, string whatsNewSummary)
    {
        if (_disposed) return;
        ShowToast(
            $"Обновлено до {versionDisplay} — Что нового",
            whatsNewSummary,
            isWarning: false);
    }

    public void NotifyNoteReminder(QuickNote note)
    {
        if (_disposed) return;
        string title = note.GetPreviewTitle();
        string body = !string.IsNullOrWhiteSpace(note.Content)
            ? (note.Content.Trim().Length > 140 ? note.Content.Trim()[..139] + "…" : note.Content.Trim())
            : "Сработал таймер заметки. Нажмите, чтобы посмотреть.";

        ShowToast(
            $"⏰ Напоминание: {title}",
            body,
            isWarning: true);
    }

    private static string ExtractShortWhatsNew(string? releaseNotes)
    {
        if (string.IsNullOrWhiteSpace(releaseNotes))
            return string.Empty;

        var bullets = releaseNotes
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.StartsWith('-') || l.StartsWith('*') || l.StartsWith('•'))
            .Select(l => l.TrimStart('-', '*', '•', ' ').Replace("**", ""))
            .Take(2)
            .ToList();

        string joined = bullets.Count > 0 ? string.Join("; ", bullets) : string.Empty;
        return joined.Length > 160 ? joined[..159] + "…" : joined;
    }

    private void ShowToast(string title, string body, bool isWarning)
    {
        try
        {
            new ToastContentBuilder()
                .AddText(title)
                .AddText(body)
                .Show();
        }
        catch (Exception ex)
        {
            LogService.Warn($"Windows Toast fallback ({ex.Message})");
            _fallbackBalloon?.Invoke(title, body, isWarning);
        }
    }

    public void Dispose()
    {
        _disposed = true;
    }
}
