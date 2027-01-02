using WirelessBatteryMonitor.Localization;
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Win32;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.PcRgb;

/// <summary>
/// Native Windows 11 Dynamic Lighting (Microsoft HID LampArray) backend.
/// Requires ZERO kernel drivers, ZERO elevation, and works out-of-the-box for all
/// Windows 11 Dynamic Lighting motherboards, chassis controllers, ARGB hubs, fans, keyboards, mice, and light bars.
/// </summary>
public sealed class WindowsDynamicLightingBackend : IDisposable
{
    private readonly ConcurrentDictionary<string, LampArray> _arrays = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int[]> _indexCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public int LastDiscoveredCount { get; private set; }

    public static bool IsDynamicLightingEnabledInWindows()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Lighting");
            if (key is null) return false;
            object? val = key.GetValue("AmbientLightingEnabled");
            return val is int i && i != 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool OpenWindowsDynamicLightingSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:personalization-lighting",
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<PcRgbDeviceDescriptor>> DiscoverDevicesAsync(CancellationToken ct = default)
    {
        var results = new List<PcRgbDeviceDescriptor>();
        if (_disposed) return results;

        try
        {
            string selector = LampArray.GetDeviceSelector();
            var infos = await DeviceInformation.FindAllAsync(selector).AsTask(ct).ConfigureAwait(false);

            var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var info in infos)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!_arrays.TryGetValue(info.Id, out var lampArray) || !lampArray.IsConnected)
                    {
                        lampArray = await LampArray.FromIdAsync(info.Id).AsTask(ct).ConfigureAwait(false);
                        if (lampArray is null || lampArray.LampCount <= 0)
                            continue;
                        _arrays[info.Id] = lampArray;
                    }

                    activeIds.Add(info.Id);

                    int count = Math.Clamp(lampArray.LampCount, 1, 2048);
                    var indices = Enumerable.Range(0, count).ToArray();
                    _indexCache[info.Id] = indices;

                    string displayName = string.IsNullOrWhiteSpace(info.Name)
                        ? $"Dynamic Lighting ({lampArray.LampArrayKind})"
                        : info.Name.Trim();

                    var category = MapLampKind(lampArray.LampArrayKind, displayName);
                    string stableId = $"lamparray:{info.Id}";

                    results.Add(new PcRgbDeviceDescriptor
                    {
                        Id = stableId,
                        Backend = PcRgbBackendKind.WindowsDynamicLighting,
                        Category = category,
                        Name = displayName,
                        Vendor = "Windows Dynamic Lighting",
                        Description = $"HID LampArray · {lampArray.LampArrayKind} · {count} LED",
                        Location = info.Id,
                        LedCount = count,
                        Zones =
                        [
                            new PcRgbZoneInfo(0, UiText.Get("Все светодиоды (LampArray)"), 0, count, count, count, 1)
                        ],
                        HardwareModes = Array.Empty<PcRgbHardwareModeInfo>(),
                        ActiveHardwareModeIndex = 0,
                        SupportsDirectMode = true,
                        SupportsHardwareModes = false,
                        SupportsSaveToFlash = false,
                        OpenRgbIndex = -1,
                        NativeId = info.Id,
                        UsbVendorId = lampArray.HardwareVendorId,
                        UsbProductId = lampArray.HardwareProductId
                    });
                }
                catch (Exception ex)
                {
                    LogService.Warn($"LampArray device '{info.Name}' skipped: {ex.Message}");
                }
            }

            // Evict disconnected LampArray references
            foreach (string key in _arrays.Keys.ToArray())
            {
                if (!activeIds.Contains(key))
                {
                    _arrays.TryRemove(key, out _);
                    _indexCache.TryRemove(key, out _);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogService.Warn($"Windows Dynamic Lighting discovery warning: {ex.Message}");
        }

        LastDiscoveredCount = results.Count;
        return results;
    }

    public bool TryApplyColors(string nativeId, ReadOnlySpan<PcRgbColor> colors, double brightnessNormalized)
    {
        if (_disposed || string.IsNullOrWhiteSpace(nativeId) || colors.Length == 0)
            return false;

        if (!_arrays.TryGetValue(nativeId, out var lampArray) || !lampArray.IsConnected)
            return false;

        try
        {
            int count = Math.Min(lampArray.LampCount, colors.Length);
            if (count <= 0) return false;

            if (!lampArray.IsEnabled)
                lampArray.IsEnabled = true;

            lampArray.BrightnessLevel = Math.Clamp(brightnessNormalized, 0.0, 1.0);

            if (count == 1)
            {
                lampArray.SetColor(Windows.UI.Color.FromArgb(255, colors[0].R, colors[0].G, colors[0].B));
                return true;
            }

            if (!_indexCache.TryGetValue(nativeId, out var indices) || indices.Length != count)
            {
                indices = Enumerable.Range(0, count).ToArray();
                _indexCache[nativeId] = indices;
            }

            var winColors = new Windows.UI.Color[count];
            for (int i = 0; i < count; i++)
            {
                var c = colors[i];
                winColors[i] = Windows.UI.Color.FromArgb(255, c.R, c.G, c.B);
            }

            lampArray.SetColorsForIndices(winColors, indices);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static PcRgbDeviceCategory MapLampKind(LampArrayKind kind, string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.Contains("fan") || lower.Contains("argb") || lower.Contains("hub") || lower.Contains("cooler"))
            return PcRgbDeviceCategory.FansAndArgb;
        if (lower.Contains("motherboard") || lower.Contains("aura") || lower.Contains("mystic") || lower.Contains("fusion"))
            return PcRgbDeviceCategory.Motherboard;
        if (lower.Contains("ram") || lower.Contains("dram") || lower.Contains("memory"))
            return PcRgbDeviceCategory.Ram;
        if (lower.Contains("gpu") || lower.Contains("rtx") || lower.Contains("radeon"))
            return PcRgbDeviceCategory.Gpu;

        return kind switch
        {
            LampArrayKind.Chassis => PcRgbDeviceCategory.Case,
            LampArrayKind.Scene or LampArrayKind.Furniture or LampArrayKind.Art => PcRgbDeviceCategory.LedStrip,
            LampArrayKind.Keyboard or LampArrayKind.Mouse or LampArrayKind.GameController or LampArrayKind.Peripheral or LampArrayKind.Wearable => PcRgbDeviceCategory.Peripheral,
            _ => PcRgbDeviceCategory.Light
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _arrays.Clear();
        _indexCache.Clear();
    }
}
