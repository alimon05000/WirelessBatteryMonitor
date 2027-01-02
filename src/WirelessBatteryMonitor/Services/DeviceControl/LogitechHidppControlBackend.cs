using WirelessBatteryMonitor.Localization;
using System.IO;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Services.DeviceControl;

/// <summary>
/// Pure parsers for Logitech HID++ 2.0 DPI list (0x2201) and Report Rate bitmask (0x8060).
/// </summary>
public static class LogitechControlParser
{
    public sealed record DpiRangeInfo(int MinDpi, int MaxDpi, int Step, List<int> DiscreteValues);

    /// <summary>
    /// Parses 0x2201 getSensorDpiList response payload (starting at report[5], after sensorIdx byte).
    /// Supports both step-encoded ranges (0xE000 | step) and discrete DPI lists.
    /// </summary>
    public static DpiRangeInfo ParseDpiList(ReadOnlySpan<byte> dpiWordsBytes)
    {
        var discrete = new List<int>();
        int min = 0;
        int max = 0;
        int step = 0;

        for (int i = 0; i + 1 < dpiWordsBytes.Length; i += 2)
        {
            ushort word = (ushort)((dpiWordsBytes[i] << 8) | dpiWordsBytes[i + 1]);
            if (word == 0)
                break;

            if ((word & 0xE000) == 0xE000)
            {
                step = word & 0x1FFF;
            }
            else
            {
                discrete.Add(word);
            }
        }

        if (step > 0 && discrete.Count >= 2)
        {
            min = discrete[0];
            max = discrete[^1];
            return new DpiRangeInfo(min, max, step, new List<int>());
        }

        if (discrete.Count > 0)
        {
            discrete.Sort();
            return new DpiRangeInfo(discrete[0], discrete[^1], 50, discrete);
        }

        return new DpiRangeInfo(200, 12000, 50, new List<int>());
    }

    /// <summary>
    /// Parses 0x8060 getReportRateList bitmask byte (bit 0=1ms/1000Hz, bit 1=2ms/500Hz, bit 3=4ms/250Hz, bit 7=8ms/125Hz).
    /// </summary>
    public static List<int> ParseReportRateList(byte mask)
    {
        var rates = new List<int>();
        if ((mask & (1 << 7)) != 0) rates.Add(125);
        if ((mask & (1 << 3)) != 0) rates.Add(250);
        if ((mask & (1 << 1)) != 0) rates.Add(500);
        if ((mask & (1 << 0)) != 0) rates.Add(1000);
        return rates;
    }

    public static int IntervalMsToHz(byte ms) => ms switch
    {
        1 => 1000,
        2 => 500,
        4 => 250,
        8 => 125,
        _ when ms > 0 => Math.Clamp(1000 / ms, 125, 1000),
        _ => 1000
    };

    public static byte HzToIntervalMs(int hz) => hz switch
    {
        >= 750 => 1,
        >= 375 => 2,
        >= 185 => 4,
        _ => 8
    };
}

/// <summary>
/// Real hardware read/write backend for Logitech HID++ 2.0 wireless &amp; wired devices
/// (G304/G305/G Pro/G502/G703/G915/MX Master/Unifying/Bolt/LIGHTSPEED):
/// - Adjustable DPI (0x2201)
/// - Report / Polling Rate (0x8060)
/// - Color LED / RGB Effects (0x8070 / 0x8071)
/// - Onboard / Host mode transition (0x8100) when needed by polling rate / RGB commands
/// </summary>
internal sealed class LogitechHidppControlBackend
{
    private const byte SoftId = 0x0D;
    private const byte LongReportId = 0x11;
    private const int LongReportLength = 20;

    private const ushort FeatureDeviceName = 0x0005;
    private const ushort FeatureAdjustableDpi = 0x2201;
    private const ushort FeatureReportRate = 0x8060;
    private const ushort FeatureColorLedEffects = 0x8070;
    private const ushort FeatureRgbEffects = 0x8071;
    private const ushort FeatureOnboardProfiles = 0x8100;

    public static async Task<bool> ProbeCapabilitiesAsync(
        ConfigurableDevice device,
        string hidPath,
        byte devIdx,
        CancellationToken ct)
    {
        using var conn = OpenFullDuplex(hidPath);
        if (conn is null) return false;

        var caps = device.Capabilities;
        bool anyFeature = false;

        // 0. Resolve true Logitech model name if device currently shows generic receiver string
        if (string.IsNullOrWhiteSpace(device.Name) ||
            device.Name.Contains("Receiver", StringComparison.OrdinalIgnoreCase))
        {
            byte? nameIdx = await ResolveFeatureAsync(conn, devIdx, FeatureDeviceName, ct);
            if (nameIdx.HasValue)
            {
                var lenResp = await RequestAsync(conn, devIdx, nameIdx.Value, funcId: 0, args: [], ct);
                if (lenResp.Success && lenResp.Parameters.Length >= 1)
                {
                    int totalLen = Math.Min((int)lenResp.Parameters[0], 64);
                    var bytes = new List<byte>(totalLen);
                    for (int off = 0; off < totalLen; off += 16)
                    {
                        var chunk = await RequestAsync(conn, devIdx, nameIdx.Value, funcId: 1, args: [(byte)off], ct);
                        if (!chunk.Success) break;
                        int take = Math.Min(16, totalLen - off);
                        for (int i = 0; i < take && i < chunk.Parameters.Length; i++)
                            if (chunk.Parameters[i] != 0) bytes.Add(chunk.Parameters[i]);
                    }
                    var resolved = System.Text.Encoding.UTF8.GetString(bytes.ToArray()).Trim();
                    if (!string.IsNullOrWhiteSpace(resolved))
                    {
                        device.Name = resolved;
                        device.ConnectionType = ConnectionType.UsbDongle;
                    }
                }
            }
        }

        // 1. Adjustable DPI (0x2201)
        byte? dpiIdx = await ResolveFeatureAsync(conn, devIdx, FeatureAdjustableDpi, ct);
        if (dpiIdx.HasValue)
        {
            var listResp = await RequestAsync(conn, devIdx, dpiIdx.Value, funcId: 1, args: [0], ct);
            var curResp = await RequestAsync(conn, devIdx, dpiIdx.Value, funcId: 2, args: [0], ct);
            if (listResp.Success && listResp.Parameters.Length >= 3)
            {
                var parsed = LogitechControlParser.ParseDpiList(listResp.Parameters.AsSpan(1));
                caps.SupportsHardwareDpi = true;
                caps.MinDpi = parsed.MinDpi;
                caps.MaxDpi = parsed.MaxDpi;
                caps.DpiStep = parsed.Step;
                caps.DiscreteDpiValues = parsed.DiscreteValues;
                caps.HardwareBackendName = "Logitech HID++ 2.0";
                anyFeature = true;
            }
            if (curResp.Success && curResp.Parameters.Length >= 3)
            {
                int curDpi = (curResp.Parameters[1] << 8) | curResp.Parameters[2];
                if (curDpi > 0) caps.CurrentHardwareDpi = curDpi;
            }
        }

        // 2. Report Rate (0x8060)
        byte? rrIdx = await ResolveFeatureAsync(conn, devIdx, FeatureReportRate, ct);
        if (rrIdx.HasValue)
        {
            var rrList = await RequestAsync(conn, devIdx, rrIdx.Value, funcId: 0, args: [], ct);
            var rrCur = await RequestAsync(conn, devIdx, rrIdx.Value, funcId: 1, args: [], ct);
            if (rrList.Success && rrList.Parameters.Length >= 1)
            {
                var rates = LogitechControlParser.ParseReportRateList(rrList.Parameters[0]);
                if (rates.Count > 0)
                {
                    caps.SupportsHardwarePollingRate = true;
                    caps.SupportedPollingRatesHz = rates;
                    anyFeature = true;
                }
            }
            if (rrCur.Success && rrCur.Parameters.Length >= 1 && rrCur.Parameters[0] > 0)
            {
                caps.CurrentPollingRateHz = LogitechControlParser.IntervalMsToHz(rrCur.Parameters[0]);
            }
        }

        // 3. Color LED Effects (0x8070) or RGB Effects (0x8071)
        byte? rgbIdx = await ResolveFeatureAsync(conn, devIdx, FeatureRgbEffects, ct);
        byte? ledIdx = rgbIdx.HasValue ? null : await ResolveFeatureAsync(conn, devIdx, FeatureColorLedEffects, ct);
        if (rgbIdx.HasValue || ledIdx.HasValue)
        {
            byte feat = rgbIdx ?? ledIdx!.Value;
            var info = await RequestAsync(conn, devIdx, feat, funcId: 0, args: [], ct);
            if (info.Success && info.Parameters.Length >= 1 && info.Parameters[0] > 0)
            {
                // Note: 0x8070 with zoneCount >= 1 on G-series mice may control RGB logo/strip LEDs
                // Check zone 0 info (fn 1) to verify it's an RGB LED rather than a non-RGB status LED if possible
                bool isRgbCapable = rgbIdx.HasValue;
                if (!isRgbCapable)
                {
                    var zoneInfo = await RequestAsync(conn, devIdx, feat, funcId: 1, args: [0], ct);
                    // On Logitech 0x8070, zoneInfo[2..3] is zone location/type and zoneInfo[4] is effect count
                    if (zoneInfo.Success && zoneInfo.Parameters.Length >= 5 && zoneInfo.Parameters[4] >= 2)
                    {
                        isRgbCapable = true;
                    }
                }

                if (isRgbCapable)
                {
                    caps.SupportsHardwareRgb = true;
                    caps.SupportsRgbEffects = true;
                    caps.RgbBackendLabel = "Logitech LIGHTSYNC / HID++";
                    anyFeature = true;
                }
            }
        }

        return anyFeature;
    }

    public static async Task<(bool Success, string Message)> ApplyAsync(
        string hidPath,
        byte devIdx,
        DeviceControlCapabilities caps,
        DeviceConfigSettings config,
        CancellationToken ct)
    {
        using var conn = OpenFullDuplex(hidPath);
        if (conn is null)
            return (false, UiText.Get("Устройство Logitech недоступно или спит (пошевелите мышью)."));

        var applied = new List<string>();
        bool switchedToHostMode = false;

        // 1. Apply Hardware DPI (0x2201)
        if (caps.SupportsHardwareDpi && config.Dpi.HasValue)
        {
            byte? dpiIdx = await ResolveFeatureAsync(conn, devIdx, FeatureAdjustableDpi, ct);
            if (dpiIdx.HasValue)
            {
                int targetDpi = caps.ClampDpi(config.Dpi.Value);
                byte hi = (byte)(targetDpi >> 8);
                byte lo = (byte)(targetDpi & 0xFF);
                var resp = await RequestAsync(conn, devIdx, dpiIdx.Value, funcId: 3, args: [0, hi, lo], ct);
                if (!resp.Success && !switchedToHostMode)
                {
                    switchedToHostMode = await TryEnableHostModeAsync(conn, devIdx, ct);
                    if (switchedToHostMode)
                        resp = await RequestAsync(conn, devIdx, dpiIdx.Value, funcId: 3, args: [0, hi, lo], ct);
                }

                if (resp.Success)
                {
                    caps.CurrentHardwareDpi = targetDpi;
                    applied.Add($"DPI {targetDpi}");
                }
            }
        }

        // 2. Apply Hardware Polling Rate (0x8060)
        if (caps.SupportsHardwarePollingRate && config.PollingRateHz.HasValue)
        {
            byte? rrIdx = await ResolveFeatureAsync(conn, devIdx, FeatureReportRate, ct);
            if (rrIdx.HasValue)
            {
                byte ms = LogitechControlParser.HzToIntervalMs(config.PollingRateHz.Value);
                var resp = await RequestAsync(conn, devIdx, rrIdx.Value, funcId: 2, args: [ms], ct);
                if (!resp.Success && !switchedToHostMode)
                {
                    // Logitech G-series requires Host Mode (0x8100 mode=2) before changing 0x8060 polling rate live
                    switchedToHostMode = await TryEnableHostModeAsync(conn, devIdx, ct);
                    if (switchedToHostMode)
                        resp = await RequestAsync(conn, devIdx, rrIdx.Value, funcId: 2, args: [ms], ct);
                }

                if (resp.Success)
                {
                    caps.CurrentPollingRateHz = LogitechControlParser.IntervalMsToHz(ms);
                    applied.Add(UiText.Format("{0} Гц", caps.CurrentPollingRateHz));
                }
            }
        }

        // 3. Apply Hardware RGB (0x8071 / 0x8070)
        if (caps.SupportsHardwareRgb && config.RgbConfigured)
        {
            var (r, g, b) = ParseHexColor(config.RgbColorHex, config.RgbBrightness);
            byte? rgbIdx = await ResolveFeatureAsync(conn, devIdx, FeatureRgbEffects, ct);
            byte? ledIdx = rgbIdx.HasValue ? null : await ResolveFeatureAsync(conn, devIdx, FeatureColorLedEffects, ct);

            if (rgbIdx.HasValue || ledIdx.HasValue)
            {
                if (!switchedToHostMode)
                    switchedToHostMode = await TryEnableHostModeAsync(conn, devIdx, ct);

                byte feat = rgbIdx ?? ledIdx!.Value;
                byte funcSet = rgbIdx.HasValue ? (byte)1 : (byte)3;
                var info = await RequestAsync(conn, devIdx, feat, funcId: 0, args: [], ct);
                int zones = info.Success && info.Parameters.Length >= 1 ? Math.Clamp((int)info.Parameters[0], 1, 4) : 1;

                byte effectId = config.RgbMode switch
                {
                    RgbEffectMode.Off => 0x00,
                    RgbEffectMode.Static => 0x01,
                    RgbEffectMode.ColorCycle => 0x03,
                    RgbEffectMode.Breathing => 0x0A,
                    _ => 0x01
                };

                ushort periodMs = (ushort)Math.Clamp(8000 - config.RgbSpeed * 65, 1000, 10000);
                byte pHi = (byte)(periodMs >> 8);
                byte pLo = (byte)(periodMs & 0xFF);
                byte intensity = (byte)Math.Clamp(config.RgbBrightness, 0, 100);

                bool anyZoneOk = false;
                for (byte z = 0; z < zones; z++)
                {
                    byte[] args = config.RgbMode switch
                    {
                        RgbEffectMode.Off => [z, 0x00, 0, 0, 0, 0, 0, 0],
                        RgbEffectMode.Static => [z, effectId, r, g, b, 0, 0, 0],
                        RgbEffectMode.ColorCycle => [z, effectId, 0, 0, 0, 0, 0, pHi, pLo, intensity],
                        RgbEffectMode.Breathing => [z, effectId, r, g, b, pHi, pLo, 0, intensity],
                        _ => [z, 0x01, r, g, b]
                    };
                    var resp = await RequestAsync(conn, devIdx, feat, funcSet, args, ct);
                    if (resp.Success) anyZoneOk = true;
                }

                if (anyZoneOk) applied.Add("RGB");
            }
        }

        return applied.Count > 0
            ? (true, UiText.Format("Применено к оборудованию: {0}", string.Join(", ", applied)))
            : (false, UiText.Get("Не удалось записать параметры в устройство (убедитесь, что устройство активно)."));
    }

    public static (byte R, byte G, byte B) ParseHexColor(string? hex, int brightnessPercent)
    {
        byte r = 0, g = 168, b = 255;
        if (!string.IsNullOrWhiteSpace(hex))
        {
            var clean = hex.Trim().TrimStart('#');
            if (clean.Length == 6 &&
                byte.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out byte pr) &&
                byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out byte pg) &&
                byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out byte pb))
            {
                r = pr; g = pg; b = pb;
            }
        }

        double scale = Math.Clamp(brightnessPercent, 0, 100) / 100.0;
        return ((byte)Math.Round(r * scale), (byte)Math.Round(g * scale), (byte)Math.Round(b * scale));
    }

    private static async Task<bool> TryEnableHostModeAsync(FullDuplexConn conn, byte devIdx, CancellationToken ct)
    {
        byte? obIdx = await ResolveFeatureAsync(conn, devIdx, FeatureOnboardProfiles, ct);
        if (!obIdx.HasValue) return false;
        var resp = await RequestAsync(conn, devIdx, obIdx.Value, funcId: 1, args: [0x02], ct);
        return resp.Success;
    }

    private static async Task<byte?> ResolveFeatureAsync(FullDuplexConn conn, byte devIdx, ushort featureId, CancellationToken ct)
    {
        var resp = await RequestAsync(conn, devIdx, 0x00, 0x00, [(byte)(featureId >> 8), (byte)(featureId & 0xFF)], ct);
        return resp.Success && resp.Parameters.Length >= 1 && resp.Parameters[0] != 0 ? resp.Parameters[0] : null;
    }

    private readonly record struct HidppResult(bool Success, byte[] Parameters);

    private static async Task<HidppResult> RequestAsync(
        FullDuplexConn conn,
        byte devIdx,
        byte featureIdx,
        byte funcId,
        byte[] args,
        CancellationToken ct)
    {
        var req = new byte[LongReportLength];
        req[0] = LongReportId;
        req[1] = devIdx;
        req[2] = featureIdx;
        req[3] = (byte)((funcId << 4) | (SoftId & 0x0F));
        for (int i = 0; i < args.Length && (4 + i) < req.Length; i++)
            req[4 + i] = args[i];

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(260);

        var buf = new byte[LongReportLength];
        Task<int> readTask = conn.ReadStream.ReadAsync(buf, 0, buf.Length, cts.Token);
        await conn.WriteStream.WriteAsync(req, 0, req.Length, cts.Token);

        while (!cts.IsCancellationRequested)
        {
            int n;
            try { n = await readTask; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new HidppResult(false, Array.Empty<byte>()); }

            if (n >= 7 && buf[1] == devIdx)
            {
                if (buf[2] == 0x8F) return new HidppResult(false, Array.Empty<byte>());
                if (buf[2] == 0xFF && buf[3] == featureIdx && (buf[4] & 0x0F) == SoftId)
                    return new HidppResult(false, Array.Empty<byte>());
                if (buf[2] == featureIdx && (buf[3] & 0x0F) == SoftId)
                {
                    var p = new byte[n - 4];
                    Array.Copy(buf, 4, p, 0, p.Length);
                    return new HidppResult(true, p);
                }
            }

            readTask = conn.ReadStream.ReadAsync(buf, 0, buf.Length, cts.Token);
        }

        return new HidppResult(false, Array.Empty<byte>());
    }

    private static FullDuplexConn? OpenFullDuplex(string hidPath)
    {
        var rh = HidNative.CreateFile(hidPath, HidNative.GENERIC_READ, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING, HidNative.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        var wh = HidNative.CreateFile(hidPath, HidNative.GENERIC_WRITE, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING, HidNative.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (rh.IsInvalid || wh.IsInvalid)
        {
            rh.Dispose();
            wh.Dispose();
            return null;
        }
        return new FullDuplexConn(rh, wh);
    }

    private sealed class FullDuplexConn : IDisposable
    {
        private readonly Microsoft.Win32.SafeHandles.SafeFileHandle _rh;
        private readonly Microsoft.Win32.SafeHandles.SafeFileHandle _wh;
        public FileStream ReadStream { get; }
        public FileStream WriteStream { get; }

        public FullDuplexConn(Microsoft.Win32.SafeHandles.SafeFileHandle rh, Microsoft.Win32.SafeHandles.SafeFileHandle wh)
        {
            _rh = rh;
            _wh = wh;
            ReadStream = new FileStream(rh, FileAccess.Read, LongReportLength, isAsync: true);
            WriteStream = new FileStream(wh, FileAccess.Write, LongReportLength, isAsync: true);
        }

        public void Dispose()
        {
            ReadStream.Dispose();
            WriteStream.Dispose();
            _rh.Dispose();
            _wh.Dispose();
        }
    }
}
