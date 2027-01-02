using WirelessBatteryMonitor.Localization;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using WirelessBatteryMonitor.Models;
using WinColor = Windows.UI.Color;

namespace WirelessBatteryMonitor.Services.DeviceControl;

/// <summary>
/// Real hardware RGB control via Microsoft Windows 11 Dynamic Lighting (Windows.Devices.Lights.LampArray).
/// Supports any HID-LampArray RGB keyboard, mouse, headset, or accessory across Razer, Corsair,
/// SteelSeries, Logitech, ASUS, HyperX, Keychron, etc.
/// </summary>
internal sealed class LampArrayRgbBackend : IDisposable
{
    public sealed record DiscoveredLampDevice(string DeviceId, string Name, Guid? ContainerId, LampArrayKind Kind);

    private readonly Dictionary<string, CancellationTokenSource> _activeAnimations = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _animLock = new();
    private bool _disposed;

    public static async Task<List<DiscoveredLampDevice>> DiscoverAsync(CancellationToken ct)
    {
        var list = new List<DiscoveredLampDevice>();
        try
        {
            var selector = LampArray.GetDeviceSelector();
            var infos = await DeviceInformation.FindAllAsync(selector, ["System.Devices.Aep.ContainerId", "System.Devices.ContainerId"])
                .AsTask(ct);

            foreach (var info in infos)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var lamp = await LampArray.FromIdAsync(info.Id).AsTask(ct);
                    if (lamp is null || !lamp.IsConnected) continue;

                    Guid? containerId = null;
                    if (info.Properties.TryGetValue("System.Devices.ContainerId", out var c1) && c1 is Guid g1 && g1 != Guid.Empty)
                        containerId = g1;
                    else if (info.Properties.TryGetValue("System.Devices.Aep.ContainerId", out var c2) && c2 is Guid g2 && g2 != Guid.Empty)
                        containerId = g2;

                    list.Add(new DiscoveredLampDevice(
                        info.Id,
                        string.IsNullOrWhiteSpace(info.Name) ? "RGB Device (Dynamic Lighting)" : info.Name,
                        containerId,
                        lamp.LampArrayKind));
                }
                catch
                {
                    // Skip inaccessible lamp array.
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"LampArray discovery warning: {ex.Message}");
        }

        return list;
    }

    public async Task<(bool Success, string Message)> ApplyAsync(
        string lampArrayDeviceId,
        DeviceConfigSettings config,
        CancellationToken ct)
    {
        StopAnimation(lampArrayDeviceId);

        try
        {
            var lamp = await LampArray.FromIdAsync(lampArrayDeviceId).AsTask(ct);
            if (lamp is null || !lamp.IsConnected)
                return (false, UiText.Get("RGB-устройство Dynamic Lighting недоступно."));

            if (config.RgbMode == RgbEffectMode.Off)
            {
                lamp.IsEnabled = false;
                return (true, UiText.Get("RGB-подсветка выключена"));
            }

            lamp.IsEnabled = true;
            lamp.BrightnessLevel = Math.Clamp(config.RgbBrightness / 100.0, 0.0, 1.0);

            var (r, g, b) = LogitechHidppControlBackend.ParseHexColor(config.RgbColorHex, 100);

            if (config.RgbMode == RgbEffectMode.Static)
            {
                lamp.SetColor(WinColor.FromArgb(255, r, g, b));
                return (true, UiText.Get("Цвет подсветки применён (Windows Dynamic Lighting)"));
            }

            // Start smooth lightweight animation loop for Breathing or ColorCycle
            var cts = new CancellationTokenSource();
            lock (_animLock)
            {
                _activeAnimations[lampArrayDeviceId] = cts;
            }

            _ = RunEffectLoopAsync(lamp, config.RgbMode, r, g, b, config.RgbSpeed, cts.Token);
            return (true, UiText.Get("Эффект подсветки запущен (Windows Dynamic Lighting)"));
        }
        catch (Exception ex)
        {
            LogService.Warn($"LampArray RGB apply error: {ex.Message}");
            return (false, UiText.Format("Ошибка управления подсветкой: {0}", ex.Message));
        }
    }

    private static async Task RunEffectLoopAsync(
        LampArray lamp,
        RgbEffectMode mode,
        byte baseR, byte baseG, byte baseB,
        int speed,
        CancellationToken ct)
    {
        double phase = 0;
        double step = 0.03 + (Math.Clamp(speed, 1, 100) / 100.0) * 0.14;

        while (!ct.IsCancellationRequested && lamp.IsConnected)
        {
            try
            {
                phase += step;
                if (mode == RgbEffectMode.Breathing)
                {
                    double factor = 0.15 + 0.85 * (0.5 + 0.5 * Math.Sin(phase));
                    lamp.SetColor(WinColor.FromArgb(
                        255,
                        (byte)Math.Round(baseR * factor),
                        (byte)Math.Round(baseG * factor),
                        (byte)Math.Round(baseB * factor)));
                }
                else if (mode == RgbEffectMode.ColorCycle)
                {
                    double hue = (phase * 35.0) % 360.0;
                    var (cr, cg, cb) = HsvToRgb(hue, 1.0, 1.0);
                    lamp.SetColor(WinColor.FromArgb(255, cr, cg, cb));
                }

                await Task.Delay(50, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                break;
            }
        }
    }

    private static (byte R, byte G, byte B) HsvToRgb(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    public void StopAnimation(string lampArrayDeviceId)
    {
        lock (_animLock)
        {
            if (_activeAnimations.TryGetValue(lampArrayDeviceId, out var cts))
            {
                cts.Cancel();
                cts.Dispose();
                _activeAnimations.Remove(lampArrayDeviceId);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_animLock)
        {
            foreach (var cts in _activeAnimations.Values)
            {
                cts.Cancel();
                cts.Dispose();
            }
            _activeAnimations.Clear();
        }
    }
}
