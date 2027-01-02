using WirelessBatteryMonitor.Localization;
using Microsoft.Win32.SafeHandles;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Providers.Parsers;

namespace WirelessBatteryMonitor.Services.DeviceControl;

/// <summary>
/// Pure binary input parsers for PlayStation DualShock 4, DualSense (USB &amp; Bluetooth), and XInput controllers.
/// </summary>
public static class GamepadInputReportParser
{
    public static bool TryParseDualShock4Axes(
        ReadOnlySpan<byte> report,
        out int lx,
        out int ly,
        out int rx,
        out int ry,
        out double l2,
        out double r2)
    {
        lx = ly = rx = ry = 128;
        l2 = r2 = 0.0;

        if (report.Length < 5)
            return false;

        if (report[0] == 0x01)
        {
            lx = report[1];
            ly = report[2];
            rx = report[3];
            ry = report[4];
            if (report.Length >= 10)
            {
                l2 = report[8] / 255.0;
                r2 = report[9] / 255.0;
            }
            return true;
        }

        if (report[0] == 0x11 && report.Length >= 7)
        {
            lx = report[3];
            ly = report[4];
            rx = report[5];
            ry = report[6];
            if (report.Length >= 12)
            {
                l2 = report[10] / 255.0;
                r2 = report[11] / 255.0;
            }
            return true;
        }

        return false;
    }

    public static bool TryParseDualSenseAxes(
        ReadOnlySpan<byte> report,
        bool isBluetooth,
        out int lx,
        out int ly,
        out int rx,
        out int ry,
        out double l2,
        out double r2)
    {
        lx = ly = rx = ry = 128;
        l2 = r2 = 0.0;

        if (report.Length < 5)
            return false;

        if (report[0] == 0x31 && report.Length >= 6)
        {
            lx = report[2];
            ly = report[3];
            rx = report[4];
            ry = report[5];
            if (report.Length >= 8)
            {
                l2 = report[6] / 255.0;
                r2 = report[7] / 255.0;
            }
            return true;
        }

        if (report[0] == 0x01)
        {
            lx = report[1];
            ly = report[2];
            rx = report[3];
            ry = report[4];
            if (isBluetooth && report.Length >= 10)
            {
                l2 = report[8] / 255.0;
                r2 = report[9] / 255.0;
            }
            else if (!isBluetooth && report.Length >= 7)
            {
                l2 = report[5] / 255.0;
                r2 = report[6] / 255.0;
            }
            return true;
        }

        return false;
    }

    /// <summary>
    /// Converts XInput signed thumbstick &amp; trigger values (-32768..32767, +Y up) into unified 16-bit HID unsigned
    /// coordinates (0..65535, 0 up) matching Windows DirectInput Xbox HID axis space.
    /// </summary>
    public static GamepadAxesSnapshot ParseXInputAxes(
        short thumbLx,
        short thumbLy,
        short thumbRx,
        short thumbRy,
        byte leftTrigger,
        byte rightTrigger,
        bool isWireless,
        string sourceLabel)
    {
        int lx = thumbLx + 32768;
        int ly = 32767 - thumbLy;
        int rx = thumbRx + 32768;
        int ry = 32767 - thumbRy;

        return new GamepadAxesSnapshot(
            RawLeftX: Math.Clamp(lx, 0, 65535),
            RawLeftY: Math.Clamp(ly, 0, 65535),
            RawRightX: Math.Clamp(rx, 0, 65535),
            RawRightY: Math.Clamp(ry, 0, 65535),
            AxisMin: 0,
            AxisMax: 65535,
            LeftTrigger: leftTrigger / 255.0,
            RightTrigger: rightTrigger / 255.0,
            Source: GamepadInputSource.XInput,
            IsWireless: isWireless,
            SourceLabel: sourceLabel,
            AxisMap: DirectInputAxisMap.Xbox);
    }

    internal static GamepadAxesSnapshot ParseXInputState(
        in XInputNative.XINPUT_STATE state,
        bool isWireless,
        string sourceLabel) =>
        ParseXInputAxes(
            state.Gamepad.sThumbLX,
            state.Gamepad.sThumbLY,
            state.Gamepad.sThumbRX,
            state.Gamepad.sThumbRY,
            state.Gamepad.bLeftTrigger,
            state.Gamepad.bRightTrigger,
            isWireless,
            sourceLabel);

    public static int SignExtendIfNeeded(uint rawValue, int logicalMin, ushort bitSize)
    {
        if (logicalMin >= 0 || bitSize == 0 || bitSize >= 32)
            return (int)rawValue;

        uint signBit = 1u << (bitSize - 1);
        if ((rawValue & signBit) != 0)
        {
            uint mask = (1u << bitSize) - 1u;
            return (int)(rawValue | ~mask);
        }

        return (int)rawValue;
    }
}

/// <summary>
/// Real-time ~60 Hz gamepad stick &amp; trigger reader supporting:
/// 1) XInput 1.4 (Xbox Series/One/Elite/360 over Bluetooth, 2.4G Wireless Adapter, USB, plus 8BitDo/generic X-Input)
/// 2) PlayStation DualShock 4 &amp; DualSense raw HID (both Bluetooth wireless and USB wired)
/// 3) Any Generic HID Gamepad / Joystick via HidP_GetValueCaps + HidP_GetUsageValue (Switch Pro, 8BitDo D-Input, etc.)
/// Starts ONLY when the calibration UI is active and releases all handles immediately when stopped.
/// </summary>
public sealed class GamepadLiveReader : IDisposable
{
    private readonly object _sync = new();
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private bool _disposed;

    public event EventHandler<GamepadAxesSnapshot>? SampleReceived;
    public event EventHandler<string>? ReaderStateChanged;

    public bool IsRunning
    {
        get
        {
            lock (_sync) return _cts is not null && !_cts.IsCancellationRequested;
        }
    }

    public void Start(ConfigurableDevice device)
    {
        Stop();
        if (_disposed) return;

        var cts = new CancellationTokenSource();
        lock (_sync)
        {
            _cts = cts;
            _worker = Task.Run(() => RunLoop(device, cts.Token), cts.Token);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _cts;
            _cts = null;
            _worker = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    private void RunLoop(ConfigurableDevice device, CancellationToken ct)
    {
        bool isWireless = device.ConnectionType is not ConnectionType.WiredUsb;

        // 1. PlayStation DualShock 4 / DualSense raw HID (both Bluetooth & USB)
        if (device.VendorId.HasValue && device.ProductId.HasValue &&
            (PlayStationReportParser.IsDualShock4(device.VendorId.Value, device.ProductId.Value) ||
             PlayStationReportParser.IsDualSense(device.VendorId.Value, device.ProductId.Value)) &&
            !string.IsNullOrWhiteSpace(device.HidPath))
        {
            RunPlayStationHidLoop(device, isWireless, ct);
            return;
        }

        // 2. XInput 1.4 (Xbox Bluetooth, Xbox 2.4G Adapter, Xbox USB, 8BitDo X-Input, generic XInput)
        if (device.XInputSlot.HasValue)
        {
            RunXInputLoop(device.XInputSlot.Value, isWireless, device.ConnectionType, ct);
            return;
        }

        // 3. Generic HID Gamepad (8BitDo D-Input, Switch Pro, Flydigi, GameSir, any USB/BT HID gamepad)
        if (!string.IsNullOrWhiteSpace(device.HidPath))
        {
            RunGenericHidLoop(device, isWireless, ct);
            return;
        }

        // 4. Last-resort fallback: scan XInput slot 0..3 if this gamepad exposes XInput without explicit slot binding
        for (uint slot = 0; slot < 4; slot++)
        {
            if (XInputNative.XInputGetState(slot, out _) == XInputNative.ERROR_SUCCESS)
            {
                RunXInputLoop(slot, isWireless, device.ConnectionType, ct);
                return;
            }
        }

        ReaderStateChanged?.Invoke(this, UiText.Get("Ожидание подключения геймпада (включите или нажмите кнопку на контроллере)..."));
    }

    private void RunXInputLoop(uint slot, bool isWireless, ConnectionType connType, CancellationToken ct)
    {
        string modeText = connType switch
        {
            ConnectionType.BluetoothClassic or ConnectionType.BluetoothLE => UiText.Get("XInput • Bluetooth (беспроводной)"),
            ConnectionType.XboxWireless or ConnectionType.UsbDongle => UiText.Get("XInput • Беспроводной (2.4 ГГц / Xbox)"),
            ConnectionType.WiredUsb => UiText.Get("XInput • USB-кабель"),
            _ => isWireless ? UiText.Get("XInput • Беспроводной") : UiText.Get("XInput • Проводной")
        };

        ReaderStateChanged?.Invoke(this, UiText.Format("Активен: {0} (слот {1})", modeText, slot + 1));

        while (!ct.IsCancellationRequested)
        {
            if (XInputNative.XInputGetState(slot, out var state) == XInputNative.ERROR_SUCCESS)
            {
                var snap = GamepadInputReportParser.ParseXInputState(state, isWireless, modeText);
                SampleReceived?.Invoke(this, snap);
            }
            else
            {
                ReaderStateChanged?.Invoke(this, UiText.Get("Контроллер временно не отвечает — нажмите любую кнопку или проверьте питание"));
                if (WaitCancel(ct, 250)) break;
                continue;
            }

            if (WaitCancel(ct, 16)) break;
        }
    }

    private void RunPlayStationHidLoop(ConfigurableDevice device, bool isWireless, CancellationToken ct)
    {
        bool isDualSense = PlayStationReportParser.IsDualSense(device.VendorId!.Value, device.ProductId!.Value);
        bool isBt = isWireless ||
                    device.HidPath!.Contains("00001124-", StringComparison.OrdinalIgnoreCase);

        string modeText = isDualSense
            ? (isBt ? UiText.Get("DualSense HID • Bluetooth (беспроводной)") : UiText.Get("DualSense HID • USB-кабель"))
            : (isBt ? UiText.Get("DualShock 4 HID • Bluetooth (беспроводной)") : UiText.Get("DualShock 4 HID • USB-кабель"));

        using var handle = HidNative.OpenHidOverlapped(device.HidPath!, writeAccess: false);
        if (handle.IsInvalid)
        {
            ReaderStateChanged?.Invoke(this, UiText.Get("Не удалось открыть HID-поток контроллера (проверьте подключение)"));
            return;
        }

        int inputLen = isBt ? 78 : 64;
        if (HidNative.HidD_GetPreparsedData(handle, out IntPtr preparsed) && preparsed != IntPtr.Zero)
        {
            try
            {
                if (HidNative.HidP_GetCaps(preparsed, out var caps) == HidNative.HIDP_STATUS_SUCCESS && caps.InputReportByteLength > 0)
                {
                    inputLen = caps.InputReportByteLength;
                }
            }
            finally
            {
                HidNative.HidD_FreePreparsedData(preparsed);
            }
        }

        ReaderStateChanged?.Invoke(this, UiText.Format("Активен: {0}", modeText));
        var buf = new byte[Math.Max(inputLen, 78)];
        long lastEmitMs = 0;

        while (!ct.IsCancellationRequested)
        {
            int read = HidNative.ReadWithTimeout(handle, buf, timeoutMs: 40);
            if (read <= 0)
                continue;

            bool parsed = isDualSense
                ? GamepadInputReportParser.TryParseDualSenseAxes(buf.AsSpan(0, read), isBt, out int lx, out int ly, out int rx, out int ry, out double l2, out double r2)
                : GamepadInputReportParser.TryParseDualShock4Axes(buf.AsSpan(0, read), out lx, out ly, out rx, out ry, out l2, out r2);

            if (!parsed)
                continue;

            // Throttle UI updates cleanly to ~60 Hz even on 250-1000 Hz USB polling controllers
            long nowMs = Environment.TickCount64;
            if (nowMs - lastEmitMs < 15)
                continue;

            lastEmitMs = nowMs;
            SampleReceived?.Invoke(this, new GamepadAxesSnapshot(
                RawLeftX: lx,
                RawLeftY: ly,
                RawRightX: rx,
                RawRightY: ry,
                AxisMin: 0,
                AxisMax: 255,
                LeftTrigger: l2,
                RightTrigger: r2,
                Source: GamepadInputSource.PlayStationHid,
                IsWireless: isBt,
                SourceLabel: modeText,
                AxisMap: DirectInputAxisMap.PlayStation));
        }
    }

    private sealed record HidAxisSpec(ushort UsagePage, ushort Usage, ushort LinkCollection, int Min, int Max, ushort BitSize);

    private void RunGenericHidLoop(ConfigurableDevice device, bool isWireless, CancellationToken ct)
    {
        using var handle = HidNative.OpenHidOverlapped(device.HidPath!, writeAccess: false);
        if (handle.IsInvalid)
        {
            ReaderStateChanged?.Invoke(this, UiText.Get("Не удалось открыть HID-интерфейс геймпада"));
            return;
        }

        if (!HidNative.HidD_GetPreparsedData(handle, out IntPtr preparsed) || preparsed == IntPtr.Zero)
        {
            ReaderStateChanged?.Invoke(this, UiText.Get("Не удалось прочитать дескриптор осей геймпада"));
            return;
        }

        try
        {
            if (HidNative.HidP_GetCaps(preparsed, out var caps) != HidNative.HIDP_STATUS_SUCCESS || caps.InputReportByteLength == 0)
            {
                ReaderStateChanged?.Invoke(this, UiText.Get("Геймпад не предоставляет входные отчёты HID"));
                return;
            }

            var axes = DiscoverHidAxes(preparsed, caps.NumberInputValueCaps);
            var (lxAxis, lyAxis, rxAxis, ryAxis, l2Axis, r2Axis) = SelectPrimaryStickAxes(axes);

            if (lxAxis is null || lyAxis is null)
            {
                ReaderStateChanged?.Invoke(this, UiText.Get("На этом HID-интерфейсе не найдены аналоговые оси X/Y"));
                return;
            }

            int globalMin = lxAxis.Min;
            int globalMax = lxAxis.Max > lxAxis.Min ? lxAxis.Max : 255;
            var axisMap = new DirectInputAxisMap(
                LeftX: Math.Clamp(lxAxis.Usage - 0x30, 0, 5),
                LeftY: Math.Clamp(lyAxis.Usage - 0x30, 0, 5),
                RightX: rxAxis is not null ? Math.Clamp(rxAxis.Usage - 0x30, 0, 5) : 2,
                RightY: ryAxis is not null ? Math.Clamp(ryAxis.Usage - 0x30, 0, 5) : 5);

            string modeText = isWireless ? UiText.Get("Generic HID • Беспроводной") : UiText.Get("Generic HID • USB-кабель");
            ReaderStateChanged?.Invoke(this, UiText.Format("Активен: {0} ({1}..{2})", modeText, globalMin, globalMax));

            var buf = new byte[caps.InputReportByteLength];
            long lastEmitMs = 0;

            // Emit an initial neutral frame so the radar becomes live immediately even before the user moves a stick
            int mid = globalMin + (globalMax - globalMin) / 2;
            SampleReceived?.Invoke(this, new GamepadAxesSnapshot(
                mid, mid, mid, mid, globalMin, globalMax, 0, 0,
                GamepadInputSource.GenericHid, isWireless, modeText, axisMap));

            while (!ct.IsCancellationRequested)
            {
                int read = HidNative.ReadWithTimeout(handle, buf, timeoutMs: 40);
                if (read <= 0)
                    continue;

                long nowMs = Environment.TickCount64;
                if (nowMs - lastEmitMs < 15)
                    continue;

                int lx = ReadAxisValue(preparsed, buf, read, lxAxis, mid);
                int ly = ReadAxisValue(preparsed, buf, read, lyAxis, mid);
                int rx = rxAxis is not null ? ReadAxisValue(preparsed, buf, read, rxAxis, mid) : mid;
                int ry = ryAxis is not null ? ReadAxisValue(preparsed, buf, read, ryAxis, mid) : mid;

                double l2 = l2Axis is not null ? ReadNormalizedTrigger(preparsed, buf, read, l2Axis) : 0.0;
                double r2 = r2Axis is not null ? ReadNormalizedTrigger(preparsed, buf, read, r2Axis) : 0.0;

                lastEmitMs = nowMs;
                SampleReceived?.Invoke(this, new GamepadAxesSnapshot(
                    RawLeftX: lx,
                    RawLeftY: ly,
                    RawRightX: rx,
                    RawRightY: ry,
                    AxisMin: globalMin,
                    AxisMax: globalMax,
                    LeftTrigger: l2,
                    RightTrigger: r2,
                    Source: GamepadInputSource.GenericHid,
                    IsWireless: isWireless,
                    SourceLabel: modeText,
                    AxisMap: axisMap));
            }
        }
        finally
        {
            HidNative.HidD_FreePreparsedData(preparsed);
        }
    }

    private static List<HidAxisSpec> DiscoverHidAxes(IntPtr preparsed, ushort count)
    {
        var result = new List<HidAxisSpec>();
        if (count == 0)
            return result;

        ushort len = count;
        var capsArr = new HidNative.HIDP_VALUE_CAPS[len];
        if (HidNative.HidP_GetValueCaps(HidNative.HIDP_REPORT_TYPE.HidP_Input, capsArr, ref len, preparsed) != HidNative.HIDP_STATUS_SUCCESS)
            return result;

        for (int i = 0; i < len; i++)
        {
            var c = capsArr[i];
            if (c.UsagePage is not (0x01 or 0x02))
                continue;

            int min = c.LogicalMin;
            int max = c.LogicalMax;
            if (max <= min)
            {
                max = c.BitSize > 0 && c.BitSize <= 16 ? (1 << c.BitSize) - 1 : 255;
                min = 0;
            }

            if (c.IsRange)
            {
                for (ushort u = c.UsageMin; u <= c.UsageMax; u++)
                {
                    result.Add(new HidAxisSpec(c.UsagePage, u, c.LinkCollection, min, max, c.BitSize));
                }
            }
            else
            {
                result.Add(new HidAxisSpec(c.UsagePage, c.Usage, c.LinkCollection, min, max, c.BitSize));
            }
        }

        return result;
    }

    private static (HidAxisSpec? Lx, HidAxisSpec? Ly, HidAxisSpec? Rx, HidAxisSpec? Ry, HidAxisSpec? L2, HidAxisSpec? R2)
        SelectPrimaryStickAxes(List<HidAxisSpec> axes)
    {
        HidAxisSpec? Find(ushort page, ushort usage) => axes.FirstOrDefault(a => a.UsagePage == page && a.Usage == usage);

        var x = Find(0x01, 0x30);
        var y = Find(0x01, 0x31);
        var z = Find(0x01, 0x32);
        var rx = Find(0x01, 0x33);
        var ry = Find(0x01, 0x34);
        var rz = Find(0x01, 0x35);

        HidAxisSpec? rightX;
        HidAxisSpec? rightY;
        HidAxisSpec? l2;
        HidAxisSpec? r2;

        // Standard DirectInput / PlayStation / 8BitDo / Switch layout uses Z + Rz for Right Stick and Rx/Ry for triggers
        // Xbox HID uses Rx + Ry for Right Stick and Z / Simulation Brake/Accelerator for triggers
        if (z is not null && rz is not null && (rx is null || ry is null || z.Max == x?.Max))
        {
            rightX = z;
            rightY = rz;
            l2 = rx ?? Find(0x02, 0xC5);
            r2 = ry ?? Find(0x02, 0xC4);
        }
        else
        {
            rightX = rx ?? z;
            rightY = ry ?? rz;
            l2 = Find(0x02, 0xC5) ?? (rightX != z ? z : null);
            r2 = Find(0x02, 0xC4) ?? (rightY != rz ? rz : null);
        }

        return (x, y, rightX, rightY, l2, r2);
    }

    private static int ReadAxisValue(IntPtr preparsed, byte[] report, int reportLen, HidAxisSpec spec, int fallback)
    {
        if (HidNative.HidP_GetUsageValue(
                HidNative.HIDP_REPORT_TYPE.HidP_Input,
                spec.UsagePage,
                spec.LinkCollection,
                spec.Usage,
                out uint val,
                preparsed,
                report,
                (uint)reportLen) == HidNative.HIDP_STATUS_SUCCESS)
        {
            return GamepadInputReportParser.SignExtendIfNeeded(val, spec.Min, spec.BitSize);
        }

        return fallback;
    }

    private static double ReadNormalizedTrigger(IntPtr preparsed, byte[] report, int reportLen, HidAxisSpec spec)
    {
        int raw = ReadAxisValue(preparsed, report, reportLen, spec, spec.Min);
        double span = spec.Max - spec.Min;
        return span > 0 ? Math.Clamp((raw - spec.Min) / span, 0.0, 1.0) : 0.0;
    }

    private static bool WaitCancel(CancellationToken ct, int ms)
    {
        try
        {
            return ct.WaitHandle.WaitOne(ms);
        }
        catch
        {
            return true;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
