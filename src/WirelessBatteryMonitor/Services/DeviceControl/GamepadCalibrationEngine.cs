using WirelessBatteryMonitor.Localization;
using System.Buffers.Binary;
using System.Diagnostics;
using Microsoft.Win32;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Providers.Parsers;

namespace WirelessBatteryMonitor.Services.DeviceControl;

public enum GamepadInputSource
{
    None = 0,
    PlayStationHid = 1,
    XInput = 2,
    GenericHid = 3
}

public readonly record struct DirectInputAxisMap(int LeftX, int LeftY, int RightX, int RightY)
{
    public static DirectInputAxisMap PlayStation => new(0, 1, 2, 5); // X, Y, Z, Rz
    public static DirectInputAxisMap Xbox => new(0, 1, 3, 4);        // X, Y, Rx, Ry
    public static DirectInputAxisMap Generic => new(0, 1, 2, 5);     // X, Y, Z, Rz

    public static DirectInputAxisMap ForDevice(ushort? vendorId, ushort? productId)
    {
        if (vendorId == PlayStationReportParser.SonyVendorId)
            return PlayStation;
        if (vendorId == 0x045E)
            return Xbox;
        return Generic;
    }
}

public readonly record struct GamepadAxesSnapshot(
    int RawLeftX,
    int RawLeftY,
    int RawRightX,
    int RawRightY,
    int AxisMin,
    int AxisMax,
    double LeftTrigger,
    double RightTrigger,
    GamepadInputSource Source,
    bool IsWireless,
    string SourceLabel,
    DirectInputAxisMap AxisMap);

/// <summary>
/// Pure math utilities for analog stick normalization, asymmetric min/center/max calibration,
/// and smooth scaled radial inner/outer deadzones.
/// </summary>
public static class StickCalibrationMath
{
    public static double NormalizeRaw(int raw, int axisMin, int axisMax)
    {
        double half = (axisMax - axisMin) / 2.0;
        if (half <= 0.0001)
            return 0.0;

        double mid = axisMin + half;
        return Math.Clamp((raw - mid) / half, -1.0, 1.0);
    }

    public static (double X, double Y) ApplyCalibration(
        int rawX,
        int rawY,
        StickAxisCalibration? cal,
        int axisMin,
        int axisMax)
    {
        double nx;
        double ny;

        if (cal is { IsCalibrated: true })
        {
            nx = NormalizeAsymmetric(rawX, cal.MinX, cal.CenterX, cal.MaxX, axisMin, axisMax);
            ny = NormalizeAsymmetric(rawY, cal.MinY, cal.CenterY, cal.MaxY, axisMin, axisMax);
        }
        else
        {
            nx = NormalizeRaw(rawX, axisMin, axisMax);
            ny = NormalizeRaw(rawY, axisMin, axisMax);
        }

        double inner = cal is not null ? Math.Clamp(cal.InnerDeadzonePercent / 100.0, 0.0, 0.45) : 0.0;
        double outer = cal is not null ? Math.Clamp(cal.OuterDeadzonePercent / 100.0, 0.0, 0.25) : 0.0;

        double mag = Math.Sqrt(nx * nx + ny * ny);
        if (mag <= inner || mag < 1e-6)
            return (0.0, 0.0);

        if (inner <= 0.0 && outer <= 0.0)
            return (nx, ny);

        double maxRadius = Math.Max(0.25, 1.0 - outer);
        double denom = Math.Max(0.05, maxRadius - inner);
        double scaledMag = Math.Clamp((mag - inner) / denom, 0.0, 1.0);

        return (
            Math.Clamp(nx / mag * scaledMag, -1.0, 1.0),
            Math.Clamp(ny / mag * scaledMag, -1.0, 1.0));
    }

    public static double ComputeRadialMagnitudePercent(double x, double y)
        => Math.Round(Math.Sqrt(x * x + y * y) * 100.0, 1);

    private static double NormalizeAsymmetric(
        int raw,
        int calMin,
        int calCenter,
        int calMax,
        int fallbackMin,
        int fallbackMax)
    {
        int effectiveMin = calMin < calCenter ? calMin : fallbackMin;
        int effectiveMax = calMax > calCenter ? calMax : fallbackMax;

        if (raw >= calCenter)
        {
            double span = effectiveMax - calCenter;
            return span > 0.5 ? Math.Clamp((raw - calCenter) / span, 0.0, 1.0) : 0.0;
        }
        else
        {
            double span = calCenter - effectiveMin;
            return span > 0.5 ? Math.Clamp((raw - calCenter) / span, -1.0, 0.0) : 0.0;
        }
    }
}

/// <summary>
/// Tracks 360-degree outer rim circularity across 72 five-degree angular sectors,
/// matching standard gamepad tester average circularity error percentages.
/// </summary>
public sealed class CircularityTracker
{
    public const int SectorCount = 72;
    private const double MinTrackRadius = 0.30;
    private readonly double[] _sectorMaxRadius = new double[SectorCount];

    public int SampledSectors { get; private set; }

    public double CoveragePercent => Math.Round((double)SampledSectors / SectorCount * 100.0, 0);

    public double AverageErrorPercent
    {
        get
        {
            if (SampledSectors == 0)
                return 0.0;

            double sumError = 0.0;
            for (int i = 0; i < SectorCount; i++)
            {
                if (_sectorMaxRadius[i] > 0.0)
                {
                    sumError += Math.Abs(_sectorMaxRadius[i] - 1.0);
                }
            }

            return Math.Round((sumError / SampledSectors) * 100.0, 1);
        }
    }

    public void Reset()
    {
        Array.Clear(_sectorMaxRadius);
        SampledSectors = 0;
    }

    public void RecordSample(double x, double y)
    {
        double radius = Math.Sqrt(x * x + y * y);
        if (radius < MinTrackRadius)
            return;

        double clampedRadius = Math.Min(radius, 1.42);
        double angleRad = Math.Atan2(y, x);
        double angleDeg = (angleRad * 180.0 / Math.PI + 360.0) % 360.0;
        int sector = (int)Math.Floor(angleDeg / (360.0 / SectorCount)) % SectorCount;

        if (_sectorMaxRadius[sector] <= 0.0)
        {
            SampledSectors++;
            _sectorMaxRadius[sector] = clampedRadius;
        }
        else if (clampedRadius > _sectorMaxRadius[sector])
        {
            _sectorMaxRadius[sector] = clampedRadius;
        }
    }

    public double GetSectorRadius(int sector) => _sectorMaxRadius[Math.Clamp(sector, 0, SectorCount - 1)];

    /// <summary>
    /// Returns screen-space (x, y) trace coordinates for sampled sectors (in order) for radar rendering.
    /// </summary>
    public List<(double X, double Y)> BuildRadarPolygon(double centerPx, double unitRadiusPx)
    {
        var points = new List<(double X, double Y)>(SectorCount);
        if (SampledSectors < 3)
            return points;

        double stepRad = 2.0 * Math.PI / SectorCount;
        for (int i = 0; i < SectorCount; i++)
        {
            double r = _sectorMaxRadius[i];
            if (r <= 0.0)
                continue;

            double angle = (i + 0.5) * stepRad;
            double px = centerPx + Math.Cos(angle) * Math.Min(r, 1.18) * unitRadiusPx;
            double py = centerPx + Math.Sin(angle) * Math.Min(r, 1.18) * unitRadiusPx;
            points.Add((px, py));
        }

        return points;
    }
}

/// <summary>
/// Universal Windows DirectInput / HID System Calibrator (HKCU, zero elevation required).
/// Works identically over Bluetooth wireless, 2.4 GHz wireless dongles, and wired USB
/// for PlayStation, Xbox, 8BitDo, Nintendo Switch, and generic HID gamepads.
/// </summary>
public static class WindowsDirectInputCalibrator
{
    private const string DirectInputRoot =
        @"System\CurrentControlSet\Control\MediaProperties\PrivateProperties\DirectInput";

    public static string BuildDeviceCalibrationRootPath(ushort vendorId, ushort productId)
        => $@"{DirectInputRoot}\VID_{vendorId:X4}&PID_{productId:X4}\Calibration";

    public static string BuildAxisRegistryPath(ushort vendorId, ushort productId, int axisIndex)
        => $@"{BuildDeviceCalibrationRootPath(vendorId, productId)}\0\Type\Axes\{axisIndex}";

    /// <summary>
    /// Encodes 12-byte little-endian DirectInput axis calibration: [Min (Int32), Center (Int32), Max (Int32)].
    /// </summary>
    public static byte[] EncodeCalibrationBytes(int min, int center, int max)
    {
        var data = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(0, 4), min);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4, 4), center);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8, 4), max);
        return data;
    }

    public static bool TryDecodeCalibrationBytes(ReadOnlySpan<byte> data, out int min, out int center, out int max)
    {
        min = center = max = 0;
        if (data.Length < 12)
            return false;

        min = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0, 4));
        center = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4, 4));
        max = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8, 4));
        return min < center && center < max;
    }

    public static bool HasSavedCalibration(ushort vendorId, ushort productId)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{BuildDeviceCalibrationRootPath(vendorId, productId)}\0\Type\Axes");
            return key is not null && key.SubKeyCount > 0;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string Message) ApplySystemCalibration(
        ushort vendorId,
        ushort productId,
        GamepadCalibrationSettings cal,
        DirectInputAxisMap axisMap)
    {
        if (vendorId == 0 || productId == 0)
            return (false, UiText.Get("Устройство не передало VID/PID — калибровка сохранена в локальный профиль."));

        try
        {
            // Ensure sensible strict ordering min < center < max before writing to Windows registry
            var (lxMin, lxMid, lxMax) = SanitizeAxisTriplet(cal.LeftStick.MinX, cal.LeftStick.CenterX, cal.LeftStick.MaxX, cal.AxisRangeMin, cal.AxisRangeMax);
            var (lyMin, lyMid, lyMax) = SanitizeAxisTriplet(cal.LeftStick.MinY, cal.LeftStick.CenterY, cal.LeftStick.MaxY, cal.AxisRangeMin, cal.AxisRangeMax);
            var (rxMin, rxMid, rxMax) = SanitizeAxisTriplet(cal.RightStick.MinX, cal.RightStick.CenterX, cal.RightStick.MaxX, cal.AxisRangeMin, cal.AxisRangeMax);
            var (ryMin, ryMid, ryMax) = SanitizeAxisTriplet(cal.RightStick.MinY, cal.RightStick.CenterY, cal.RightStick.MaxY, cal.AxisRangeMin, cal.AxisRangeMax);

            string cal0Path = $@"{BuildDeviceCalibrationRootPath(vendorId, productId)}\0";
            using (var cal0 = Registry.CurrentUser.CreateSubKey(cal0Path))
            {
                if (cal0.GetValue("Flags1") is null)
                {
                    cal0.SetValue("Flags1", new byte[4], RegistryValueKind.Binary);
                }
            }

            WriteAxis(vendorId, productId, axisMap.LeftX, lxMin, lxMid, lxMax);
            WriteAxis(vendorId, productId, axisMap.LeftY, lyMin, lyMid, lyMax);
            WriteAxis(vendorId, productId, axisMap.RightX, rxMin, rxMid, rxMax);
            WriteAxis(vendorId, productId, axisMap.RightY, ryMin, ryMid, ryMax);

            XInputNative.JoyConfigChanged(0);

            return (true, UiText.Format("Системная калибровка Windows применена (VID_{0:X4}&PID_{1:X4})", vendorId, productId));
        }
        catch (Exception ex)
        {
            LogService.Warn($"Windows DirectInput calibration write warning: {ex.Message}");
            return (false, UiText.Format("Не удалось записать системную калибровку: {0}", ex.Message));
        }
    }

    public static (bool Success, string Message) ResetSystemCalibration(ushort vendorId, ushort productId)
    {
        if (vendorId == 0 || productId == 0)
            return (true, UiText.Get("Локальная калибровка сброшена."));

        try
        {
            string root = BuildDeviceCalibrationRootPath(vendorId, productId);
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
            XInputNative.JoyConfigChanged(0);
            return (true, UiText.Get("Системная калибровка Windows сброшена к заводским параметрам"));
        }
        catch (Exception ex)
        {
            LogService.Warn($"Windows DirectInput calibration reset warning: {ex.Message}");
            return (false, UiText.Format("Не удалось сбросить калибровку: {0}", ex.Message));
        }
    }

    public static bool OpenWindowsGameControllersPanel()
    {
        try
        {
            Process.Start(new ProcessStartInfo("joy.cpl") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            LogService.Warn($"Failed to launch joy.cpl: {ex.Message}");
            return false;
        }
    }

    private static void WriteAxis(ushort vid, ushort pid, int axisIndex, int min, int center, int max)
    {
        string path = BuildAxisRegistryPath(vid, pid, axisIndex);
        using var key = Registry.CurrentUser.CreateSubKey(path);
        key.SetValue("Calibration", EncodeCalibrationBytes(min, center, max), RegistryValueKind.Binary);
    }

    public static (int Min, int Center, int Max) SanitizeAxisTriplet(int min, int center, int max, int rangeMin, int rangeMax)
    {
        int safeRangeMin = Math.Min(rangeMin, rangeMax);
        int safeRangeMax = Math.Max(rangeMin, rangeMax);
        if (safeRangeMax - safeRangeMin < 4)
        {
            safeRangeMin = 0;
            safeRangeMax = 255;
        }

        int safeCenter = Math.Clamp(center, safeRangeMin + 1, safeRangeMax - 1);
        int safeMin = Math.Clamp(min, safeRangeMin, safeCenter - 1);
        int safeMax = Math.Clamp(max, safeCenter + 1, safeRangeMax);
        return (safeMin, safeCenter, safeMax);
    }
}

public enum PlayStationCalAction : byte
{
    Start = 1,
    Finish = 2,
    Sample = 3
}

public enum PlayStationCalTarget : byte
{
    StickCenter = 1,
    StickRange = 2
}

/// <summary>
/// Pure HID Feature Report builders and safe hardware calibration routines for Sony DualSense (PS5)
/// and DualShock 4 (PS4) controllers (USB hardware RAM calibration + explicit opt-in NVS Flash save).
/// </summary>
public static class PlayStationHardwareCalibrator
{
    // DualSense (PS5) report IDs and exact verification codes
    public const byte Ds5NvsSetReportId = 0x80;
    public const byte Ds5NvsGetReportId = 0x81;
    public const byte Ds5CalSetReportId = 0x82;
    public const byte Ds5CalGetReportId = 0x83;

    // DualShock 4 (PS4) report IDs and exact verification codes
    public const byte Ds4CalSetReportId = 0x90;
    public const byte Ds4CalGet1ReportId = 0x91;
    public const byte Ds4CalGet2ReportId = 0x92;
    public const byte Ds4NvsSetReportId = 0xA0;

    public static byte[] BuildDualSenseCalibrationReport(PlayStationCalAction action, PlayStationCalTarget target, int reportLength = 64)
    {
        int len = Math.Max(reportLength, 8);
        var buf = new byte[len];
        buf[0] = Ds5CalSetReportId;
        buf[1] = (byte)action;
        buf[2] = 0x01; // Device = Analog Sticks
        buf[3] = (byte)target;
        return buf;
    }

    public static byte[] BuildDualSenseNvsUnlockReport(int reportLength = 64)
    {
        int len = Math.Max(reportLength, 8);
        var buf = new byte[len];
        buf[0] = Ds5NvsSetReportId;
        buf[1] = 3;
        buf[2] = 2;
        buf[3] = 101;
        buf[4] = 50;
        buf[5] = 64;
        buf[6] = 12;
        return buf;
    }

    public static byte[] BuildDualSenseNvsLockReport(int reportLength = 64)
    {
        int len = Math.Max(reportLength, 8);
        var buf = new byte[len];
        buf[0] = Ds5NvsSetReportId;
        buf[1] = 3;
        buf[2] = 1;
        return buf;
    }

    public static byte[] BuildDualShock4CalibrationReport(PlayStationCalAction action, PlayStationCalTarget target, int reportLength = 64)
    {
        int len = Math.Max(reportLength, 8);
        var buf = new byte[len];
        buf[0] = Ds4CalSetReportId;
        buf[1] = (byte)action;
        buf[2] = 0x01; // Device = Analog Sticks
        buf[3] = (byte)target;
        return buf;
    }

    public static byte[] BuildDualShock4NvsUnlockReport(int reportLength = 64)
    {
        int len = Math.Max(reportLength, 8);
        var buf = new byte[len];
        buf[0] = Ds4NvsSetReportId;
        buf[1] = 10;
        buf[2] = 2;
        buf[3] = 0x3E;
        buf[4] = 0x71;
        buf[5] = 0x7F;
        buf[6] = 0x89;
        return buf;
    }

    public static byte[] BuildDualShock4NvsLockReport(int reportLength = 64)
    {
        int len = Math.Max(reportLength, 8);
        var buf = new byte[len];
        buf[0] = Ds4NvsSetReportId;
        buf[1] = 10;
        buf[2] = 1;
        buf[3] = 0;
        return buf;
    }

    public static bool VerifyDualSenseCalibrationAck(ReadOnlySpan<byte> response, PlayStationCalTarget target, bool isFinished)
    {
        if (response.Length < 4)
            return false;

        uint word = BinaryPrimitives.ReadUInt32BigEndian(response);
        uint expected = (target, isFinished) switch
        {
            (PlayStationCalTarget.StickCenter, false) => 0x83010101u,
            (PlayStationCalTarget.StickCenter, true) => 0x83010102u,
            (PlayStationCalTarget.StickRange, false) => 0x83010201u,
            (PlayStationCalTarget.StickRange, true) => 0x83010202u,
            _ => 0u
        };
        return word == expected;
    }

    public static bool VerifyDualShock4CalibrationAck(ReadOnlySpan<byte> resp91, ReadOnlySpan<byte> resp92, PlayStationCalTarget target, bool isFinished)
    {
        if (resp91.Length < 4 || resp92.Length < 4)
            return false;

        uint d1 = BinaryPrimitives.ReadUInt32BigEndian(resp91);
        uint d2 = BinaryPrimitives.ReadUInt32BigEndian(resp92);

        return (target, isFinished) switch
        {
            (PlayStationCalTarget.StickCenter, false) => d1 == 0x91010101u && d2 == 0x920101FFu,
            (PlayStationCalTarget.StickCenter, true) => d1 == 0x91010102u && d2 == 0x92010101u,
            (PlayStationCalTarget.StickRange, false) => d1 == 0x91010201u && d2 == 0x920102FFu,
            (PlayStationCalTarget.StickRange, true) => d1 == 0x91010202u && d2 == 0x92010201u,
            _ => false
        };
    }

    public static bool IsWirelessPlayStation(ConfigurableDevice device)
    {
        return device.ConnectionType is ConnectionType.BluetoothClassic or ConnectionType.BluetoothLE or ConnectionType.UsbDongle ||
               (!string.IsNullOrWhiteSpace(device.HidPath) &&
                device.HidPath.Contains("00001124-", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Runs temporary (RAM) center calibration on Sony DualShock 4 / DualSense hardware.
    /// Leaves the sticks untouched during execution (~500 ms). Safe &amp; reversible on controller reboot.
    /// </summary>
    public static Task<(bool Success, string Message)> CalibrateCenterInHardwareRamAsync(
        ConfigurableDevice device,
        CancellationToken ct = default)
        => Task.Run(() => CalibrateCenterSync(device, ct), ct);

    public static Task<(bool Success, string Message)> BeginRangeCalibrationInHardwareRamAsync(
        ConfigurableDevice device,
        CancellationToken ct = default)
        => Task.Run(() => RunRangePhaseSync(device, isFinish: false, ct), ct);

    public static Task<(bool Success, string Message)> FinishRangeCalibrationInHardwareRamAsync(
        ConfigurableDevice device,
        CancellationToken ct = default)
        => Task.Run(() => RunRangePhaseSync(device, isFinish: true, ct), ct);

    public static Task<(bool Success, string Message)> CommitHardwareCalibrationToFlashAsync(
        ConfigurableDevice device,
        CancellationToken ct = default)
        => Task.Run(() => CommitToFlashSync(device, ct), ct);

    private static (bool Success, string Message) CalibrateCenterSync(ConfigurableDevice device, CancellationToken ct)
    {
        if (!TryOpenPlayStationDevice(device, out var handle, out bool isDualSense, out int featureLen, out string? error))
            return (false, error!);

        using (handle)
        {
            try
            {
                if (isDualSense)
                {
                    if (!SendAndVerifyDs5(handle, PlayStationCalAction.Start, PlayStationCalTarget.StickCenter, featureLen, isFinished: false))
                        return (false, UiText.Get("Контроллер DualSense отклонил запуск аппаратной калибровки (подключите напрямую по USB)."));

                    for (int i = 0; i < 3; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        Thread.Sleep(120);
                        if (!SendAndVerifyDs5(handle, PlayStationCalAction.Sample, PlayStationCalTarget.StickCenter, featureLen, isFinished: false))
                            return (false, UiText.Get("Ошибка считывания центра стиков DualSense."));
                    }

                    Thread.Sleep(100);
                    if (!SendAndVerifyDs5(handle, PlayStationCalAction.Finish, PlayStationCalTarget.StickCenter, featureLen, isFinished: true))
                        return (false, UiText.Get("Не удалось завершить калибровку центра DualSense."));

                    return (true, UiText.Get("Аппаратный центр DualSense обновлён в ОЗУ контроллера! Проверьте стики на радаре."));
                }
                else
                {
                    if (!SendAndVerifyDs4(handle, PlayStationCalAction.Start, PlayStationCalTarget.StickCenter, featureLen, isFinished: false))
                        return (false, UiText.Get("Контроллер DualShock 4 отклонил запуск аппаратной калибровки (подключите напрямую по USB)."));

                    for (int i = 0; i < 2; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!SendAndVerifyDs4(handle, PlayStationCalAction.Sample, PlayStationCalTarget.StickCenter, featureLen, isFinished: false))
                            return (false, UiText.Get("Ошибка считывания центра стиков DualShock 4."));
                    }

                    if (!SendAndVerifyDs4(handle, PlayStationCalAction.Finish, PlayStationCalTarget.StickCenter, featureLen, isFinished: true))
                        return (false, UiText.Get("Не удалось завершить калибровку центра DualShock 4."));

                    return (true, UiText.Get("Аппаратный центр DualShock 4 обновлён в ОЗУ контроллера! Проверьте стики на радаре."));
                }
            }
            catch (OperationCanceledException)
            {
                return (false, UiText.Get("Калибровка отменена."));
            }
            catch (Exception ex)
            {
                LogService.Warn($"PlayStation hardware center calibration warning: {ex.Message}");
                return (false, UiText.Format("Ошибка аппаратной калибровки: {0}", ex.Message));
            }
        }
    }

    private static (bool Success, string Message) RunRangePhaseSync(ConfigurableDevice device, bool isFinish, CancellationToken ct)
    {
        if (!TryOpenPlayStationDevice(device, out var handle, out bool isDualSense, out int featureLen, out string? error))
            return (false, error!);

        using (handle)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var action = isFinish ? PlayStationCalAction.Finish : PlayStationCalAction.Start;
                bool ok = isDualSense
                    ? SendAndVerifyDs5(handle, action, PlayStationCalTarget.StickRange, featureLen, isFinished: isFinish)
                    : SendAndVerifyDs4(handle, action, PlayStationCalTarget.StickRange, featureLen, isFinished: isFinish);

                if (!ok)
                {
                    return (false, isFinish
                        ? UiText.Get("Контроллер не подтвердил завершение калибровки радиуса.")
                        : UiText.Get("Контроллер отклонил запуск аппаратной калибровки радиуса (подключите по USB)."));
                }

                return (true, isFinish
                    ? UiText.Get("Аппаратный радиус стиков обновлён в ОЗУ контроллера!")
                    : UiText.Get("Покрутите оба стика по полному кругу 3–4 раза, затем нажмите «Завершить радиус (ОЗУ)»."));
            }
            catch (Exception ex)
            {
                LogService.Warn($"PlayStation hardware range calibration warning: {ex.Message}");
                return (false, UiText.Format("Ошибка аппаратной калибровки радиуса: {0}", ex.Message));
            }
        }
    }

    private static (bool Success, string Message) CommitToFlashSync(ConfigurableDevice device, CancellationToken ct)
    {
        if (!TryOpenPlayStationDevice(device, out var handle, out bool isDualSense, out int featureLen, out string? error))
            return (false, error!);

        using (handle)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                if (isDualSense)
                {
                    var unlock = BuildDualSenseNvsUnlockReport(featureLen);
                    if (!HidNative.HidD_SetFeature(handle, unlock, (uint)unlock.Length))
                        return (false, UiText.Get("Не удалось разблокировать NVS-память DualSense (требуется USB-подключение)."));

                    var statusBuf = new byte[featureLen];
                    statusBuf[0] = Ds5NvsGetReportId;
                    HidNative.HidD_GetFeature(handle, statusBuf, (uint)statusBuf.Length);

                    Thread.Sleep(120);

                    var lockRep = BuildDualSenseNvsLockReport(featureLen);
                    if (!HidNative.HidD_SetFeature(handle, lockRep, (uint)lockRep.Length))
                        return (false, UiText.Get("Не удалось зафиксировать изменения в NVS DualSense."));

                    Array.Clear(statusBuf);
                    statusBuf[0] = Ds5NvsGetReportId;
                    HidNative.HidD_GetFeature(handle, statusBuf, (uint)statusBuf.Length);

                    return (true, UiText.Get("Калибровка навсегда записана во Flash-память DualSense! Сохранится и на ПК, и на PS5."));
                }
                else
                {
                    var unlock = BuildDualShock4NvsUnlockReport(featureLen);
                    if (!HidNative.HidD_SetFeature(handle, unlock, (uint)unlock.Length))
                        return (false, UiText.Get("Не удалось разблокировать NVS-память DualShock 4 (требуется USB-подключение)."));

                    Thread.Sleep(150);

                    var lockRep = BuildDualShock4NvsLockReport(featureLen);
                    if (!HidNative.HidD_SetFeature(handle, lockRep, (uint)lockRep.Length))
                        return (false, UiText.Get("Не удалось зафиксировать изменения в NVS DualShock 4."));

                    return (true, UiText.Get("Калибровка навсегда записана во Flash-память DualShock 4! Сохранится и на ПК, и на PS4/PS5."));
                }
            }
            catch (Exception ex)
            {
                LogService.Warn($"PlayStation NVS flash write warning: {ex.Message}");
                return (false, UiText.Format("Ошибка записи во Flash: {0}", ex.Message));
            }
        }
    }

    private static bool SendAndVerifyDs5(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        PlayStationCalAction action,
        PlayStationCalTarget target,
        int featureLen,
        bool isFinished)
    {
        var req = BuildDualSenseCalibrationReport(action, target, featureLen);
        if (!HidNative.HidD_SetFeature(handle, req, (uint)req.Length))
            return false;

        Thread.Sleep(60);
        var resp = new byte[featureLen];
        resp[0] = Ds5CalGetReportId;
        if (!HidNative.HidD_GetFeature(handle, resp, (uint)resp.Length))
            return false;

        return VerifyDualSenseCalibrationAck(resp, target, isFinished);
    }

    private static bool SendAndVerifyDs4(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        PlayStationCalAction action,
        PlayStationCalTarget target,
        int featureLen,
        bool isFinished)
    {
        var req = BuildDualShock4CalibrationReport(action, target, featureLen);
        if (!HidNative.HidD_SetFeature(handle, req, (uint)req.Length))
            return false;

        Thread.Sleep(200);
        var r91 = new byte[featureLen];
        r91[0] = Ds4CalGet1ReportId;
        if (!HidNative.HidD_GetFeature(handle, r91, (uint)r91.Length))
            return false;

        var r92 = new byte[featureLen];
        r92[0] = Ds4CalGet2ReportId;
        if (!HidNative.HidD_GetFeature(handle, r92, (uint)r92.Length))
            return false;

        return VerifyDualShock4CalibrationAck(r91, r92, target, isFinished);
    }

    private static bool TryOpenPlayStationDevice(
        ConfigurableDevice device,
        out Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        out bool isDualSense,
        out int featureLen,
        out string? error)
    {
        handle = new Microsoft.Win32.SafeHandles.SafeFileHandle(IntPtr.Zero, ownsHandle: false);
        isDualSense = false;
        featureLen = 64;
        error = null;

        if (!device.VendorId.HasValue || !device.ProductId.HasValue)
        {
            error = UiText.Get("Не определены VID/PID контроллера.");
            return false;
        }

        isDualSense = PlayStationReportParser.IsDualSense(device.VendorId.Value, device.ProductId.Value);
        bool isDs4 = PlayStationReportParser.IsDualShock4(device.VendorId.Value, device.ProductId.Value);
        if (!isDualSense && !isDs4)
        {
            error = UiText.Get("Аппаратная калибровка Flash поддерживается только для DualShock 4 и DualSense.");
            return false;
        }

        if (IsWirelessPlayStation(device))
        {
            error = UiText.Get("Прошивка Sony разрешает запись в память геймпада только по USB-кабелю. Для беспроводного режима используйте системную калибровку Windows выше — она работает по Bluetooth!");
            return false;
        }

        if (string.IsNullOrWhiteSpace(device.HidPath))
        {
            error = UiText.Get("HID-интерфейс контроллера не найден. Переподключите USB-кабель.");
            return false;
        }

        handle = HidNative.CreateFile(
            device.HidPath,
            HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
            HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero,
            HidNative.OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            error = UiText.Get("Нет доступа к HID-интерфейсу контроллера (закройте DS4Windows / браузерные утилиты калибровки и попробуйте снова).");
            return false;
        }

        if (HidNative.HidD_GetPreparsedData(handle, out IntPtr preparsed) && preparsed != IntPtr.Zero)
        {
            try
            {
                if (HidNative.HidP_GetCaps(preparsed, out var caps) == HidNative.HIDP_STATUS_SUCCESS && caps.FeatureReportByteLength > 0)
                {
                    featureLen = caps.FeatureReportByteLength;
                }
            }
            finally
            {
                HidNative.HidD_FreePreparsedData(preparsed);
            }
        }

        return true;
    }
}
