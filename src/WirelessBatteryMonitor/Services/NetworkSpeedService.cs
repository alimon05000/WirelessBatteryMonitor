using WirelessBatteryMonitor.Localization;
using System.Diagnostics;
using System.Net.NetworkInformation;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services;

public readonly record struct NetworkSpeedSnapshot(
    double DownloadBytesPerSec,
    double UploadBytesPerSec,
    string DownloadText,
    string UploadText);

public static class NetworkSpeedFormatter
{
    public static string Format(double bytesPerSecond, NetworkSpeedUnit unit)
    {
        if (bytesPerSecond < 0 || double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond))
            bytesPerSecond = 0;

        if (unit == NetworkSpeedUnit.BitsPerSecond)
        {
            double bits = bytesPerSecond * 8.0;
            if (bits < 1000.0)
                return UiText.Get("0 Кбит/с");
            if (bits < 1_000_000.0)
                return UiText.Format("{0:F0} Кбит/с", bits / 1000.0);
            if (bits < 1_000_000_000.0)
                return UiText.Format("{0:F1} Мбит/с", bits / 1_000_000.0);
            return UiText.Format("{0:F2} Гбит/с", bits / 1_000_000_000.0);
        }
        else
        {
            if (bytesPerSecond < 1024.0)
                return UiText.Format("{0:F0} КБ/с", Math.Round(bytesPerSecond / 1024.0));
            if (bytesPerSecond < 1024.0 * 1024.0)
                return UiText.Format("{0:F0} КБ/с", bytesPerSecond / 1024.0);
            if (bytesPerSecond < 1024.0 * 1024.0 * 1024.0)
                return UiText.Format("{0:F1} МБ/с", bytesPerSecond / (1024.0 * 1024.0));
            return UiText.Format("{0:F2} ГБ/с", bytesPerSecond / (1024.0 * 1024.0 * 1024.0));
        }
    }
}

/// <summary>
/// Lightweight real-time Windows network download/upload speed monitor.
/// Only runs its 1-second timer when enabled in Settings (zero overhead when disabled).
/// </summary>
public sealed class NetworkSpeedService : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private long _prevRx;
    private long _prevTx;
    private long _prevTimestamp;
    private bool _hasBaseline;
    private bool _disposed;

    public event EventHandler<NetworkSpeedSnapshot>? SpeedUpdated;

    public NetworkSpeedService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public void StartIfEnabled()
    {
        if (_disposed) return;
        SyncState(_settingsService.Current.ShowNetworkSpeedInTaskbar);
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (_disposed) return;
        SyncState(settings.ShowNetworkSpeedInTaskbar);
    }

    private void SyncState(bool shouldRun)
    {
        lock (_lock)
        {
            if (shouldRun && _cts is null)
            {
                _hasBaseline = false;
                _cts = new CancellationTokenSource();
                var ct = _cts.Token;
                _ = Task.Run(() => PollLoopAsync(ct), ct);
            }
            else if (!shouldRun && _cts is not null)
            {
                _cts.Cancel();
                _cts.Dispose();
                _cts = null;
                _hasBaseline = false;
            }
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var (rx, tx) = ReadTotalBytes();
                long nowTicks = Stopwatch.GetTimestamp();

                if (_hasBaseline)
                {
                    double elapsedSec = (double)(nowTicks - _prevTimestamp) / Stopwatch.Frequency;
                    if (elapsedSec is > 0.2 and < 5.0 && rx >= _prevRx && tx >= _prevTx)
                    {
                        double down = (rx - _prevRx) / elapsedSec;
                        double up = (tx - _prevTx) / elapsedSec;
                        var unit = _settingsService.Current.NetworkSpeedUnit;

                        SpeedUpdated?.Invoke(this, new NetworkSpeedSnapshot(
                            down,
                            up,
                            NetworkSpeedFormatter.Format(down, unit),
                            NetworkSpeedFormatter.Format(up, unit)));
                    }
                }
                else
                {
                    var unit = _settingsService.Current.NetworkSpeedUnit;
                    SpeedUpdated?.Invoke(this, new NetworkSpeedSnapshot(
                        0, 0,
                        NetworkSpeedFormatter.Format(0, unit),
                        NetworkSpeedFormatter.Format(0, unit)));
                }

                _prevRx = rx;
                _prevTx = tx;
                _prevTimestamp = nowTicks;
                _hasBaseline = true;

                await Task.Delay(1000, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LogService.Warn($"Network speed sampling warning: {ex.Message}");
                _hasBaseline = false;
                try { await Task.Delay(2000, ct); } catch { break; }
            }
        }
    }

    private static (long Rx, long Tx) ReadTotalBytes()
    {
        long rx = 0;
        long tx = 0;

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;

            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            var desc = nic.Description;
            if (desc.Contains("Filter", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("QoS", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                var stats = nic.GetIPStatistics();
                rx += stats.BytesReceived;
                tx += stats.BytesSent;
            }
            catch
            {
                // Skip transient interface errors.
            }
        }

        return (rx, tx);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        SyncState(false);
    }
}
