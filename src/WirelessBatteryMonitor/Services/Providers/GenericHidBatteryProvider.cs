using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Services.Providers;

/// <summary>
/// Generic standard HID battery provider.
/// Inspects HID Report Descriptors for standard USB HID Battery Strength (UsagePage 0x06, Usage 0x20)
/// or Power/Battery System RemainingCapacity (UsagePage 0x85, Usage 0x65/0x66) feature/input reports.
/// Covers compatible wireless headsets, mice, keyboards, and styluses over USB dongles or Bluetooth HID.
/// </summary>
internal sealed class GenericHidBatteryProvider : IDeviceProvider
{
    private const ushort UsagePageGenericDevice = 0x06;
    private const ushort UsageBatteryStrength = 0x20;

    private const ushort UsagePageBatterySystem = 0x85;
    private const ushort UsageAbsoluteSoc = 0x65;
    private const ushort UsageRemainingCapacity = 0x66;

    // Cache paths confirmed to lack a standard HID battery descriptor so we never repeatedly open mouse/keyboard handles!
    private readonly HashSet<string> _nonBatteryPaths = new(StringComparer.OrdinalIgnoreCase);
    private List<HidNative.HidDeviceInfo>? _lastSnapshotRef;

    public string Name => "Standard HID Battery";

    public Task<IReadOnlyList<DeviceReading>> PollAsync(CancellationToken cancellationToken)
        => Task.Run<IReadOnlyList<DeviceReading>>(() => PollSync(cancellationToken), cancellationToken);

    private List<DeviceReading> PollSync(CancellationToken cancellationToken)
    {
        var results = new List<DeviceReading>();
        var devices = HidNative.GetCachedHidDevices();
        if (!ReferenceEquals(devices, _lastSnapshotRef))
        {
            _nonBatteryPaths.Clear();
            _lastSnapshotRef = devices;
        }

        foreach (var dev in devices)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            // NEVER open standard mouse/keyboard tracking collections or brands handled by dedicated providers!
            if (dev.UsagePage == 0x01 && dev.Usage is 0x02 or 0x06)
                continue;

            if (dev.VendorId is Parsers.LogitechHidppParser.LogitechVendorId
                or Parsers.RadioDongleParsers.LamzuAuroraVid1
                or Parsers.RadioDongleParsers.LamzuAuroraVid2
                or 0x3554 // CompX / AULA 2.4G
                or Parsers.RadioDongleParsers.RazerVid
                or Parsers.RadioDongleParsers.SteelSeriesVid
                or Parsers.RadioDongleParsers.CorsairVid
                or Parsers.RadioDongleParsers.HyperXKingstonVid
                or Parsers.RadioDongleParsers.HyperXHpVid
                or Parsers.RadioDongleParsers.EightBitDoVid
                or Parsers.RadioDongleParsers.MchoseRealtekVid
                or Parsers.RadioDongleParsers.MchoseG3Vid
                or Parsers.RadioDongleParsers.MchoseKeyboardVid
                or Parsers.RadioDongleParsers.MchoseV9ProVid
                or Parsers.RadioDongleParsers.MchoseG7Vid)
            {
                continue;
            }

            // Skip known PlayStation/Switch/Xbox gamepads (handled by dedicated bitfield/report parsers!)
            // Xbox HID Report 0x04 uses packed bitfields (e.g. 0x84 = 132 = EMPTY!) which naive linear scaling clamps to 100%!
            if (Parsers.PlayStationReportParser.IsDualShock4(dev.VendorId, dev.ProductId) ||
                Parsers.PlayStationReportParser.IsDualSense(dev.VendorId, dev.ProductId) ||
                Parsers.SwitchReportParser.IsSwitchController(dev.VendorId, dev.ProductId) ||
                Parsers.XboxBatteryParser.IsXboxController(dev.VendorId, dev.ProductId))
            {
                continue;
            }

            if (dev.UsagePage == 0x84) // Usually desktop UPS, skip unless explicitly Battery System peripheral
                continue;

            if (_nonBatteryPaths.Contains(dev.DevicePath))
                continue;

            int? pct = TryReadStandardHidBatteryPercent(dev, out bool hasBatteryUsage);
            if (!hasBatteryUsage)
                _nonBatteryPaths.Add(dev.DevicePath);

            if (!pct.HasValue)
                continue;

            string name = !string.IsNullOrWhiteSpace(dev.ProductName)
                ? dev.ProductName
                : $"HID Device ({dev.VendorId:X4}:{dev.ProductId:X4})";

            bool isBt = dev.DevicePath.Contains("00001124-", StringComparison.OrdinalIgnoreCase) ||
                        dev.DevicePath.Contains("bthle", StringComparison.OrdinalIgnoreCase);

            string fallbackId = dev.ContainerId.HasValue
                ? $"hidcontainer:{dev.ContainerId.Value:N}"
                : $"hid:{dev.VendorId:x4}:{dev.ProductId:x4}:{dev.SerialNumber ?? "0"}";

            results.Add(new DeviceReading
            {
                ProviderName = "HID Battery Descriptor",
                FallbackId = fallbackId,
                ContainerId = dev.ContainerId,
                VendorId = dev.VendorId,
                ProductId = dev.ProductId,
                SerialNumber = dev.SerialNumber,
                Name = name,
                NamePriority = 55,
                DeviceType = DeviceClassifier.Classify(name, hidUsagePage: dev.UsagePage, hidUsage: dev.Usage, vendorId: dev.VendorId, productId: dev.ProductId),
                ConnectionType = isBt ? ConnectionType.BluetoothLE : ConnectionType.Radio24Ghz,
                BatteryPercent = pct.Value,
                BatteryStatus = BatteryStatus.Discharging,
                BatteryConfidence = 90,
                IsConnected = true
            });
        }

        return results;
    }

    private static int? TryReadStandardHidBatteryPercent(HidNative.HidDeviceInfo dev, out bool hasBatteryUsage)
    {
        hasBatteryUsage = false;
        try
        {
            using var handle = HidNative.CreateFile(
                dev.DevicePath,
                0,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero,
                HidNative.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid)
                return null;

            if (!HidNative.HidD_GetPreparsedData(handle, out IntPtr preparsed) || preparsed == IntPtr.Zero)
                return null;

            try
            {
                if (HidNative.HidP_GetCaps(preparsed, out var caps) != HidNative.HIDP_STATUS_SUCCESS)
                    return null;

                // Check Feature ValueCaps first (clean, non-blocking HidD_GetFeature)
                int? featurePct = TryReadFromReportType(handle, preparsed, caps.NumberFeatureValueCaps, caps.FeatureReportByteLength, HidNative.HIDP_REPORT_TYPE.HidP_Feature, out bool featHasUsage);
                if (featHasUsage) hasBatteryUsage = true;
                if (featurePct.HasValue)
                    return featurePct;

                // Check Input ValueCaps via HidD_GetInputReport
                int? inputPct = TryReadFromReportType(handle, preparsed, caps.NumberInputValueCaps, caps.InputReportByteLength, HidNative.HIDP_REPORT_TYPE.HidP_Input, out bool inHasUsage);
                if (inHasUsage) hasBatteryUsage = true;
                if (inputPct.HasValue)
                    return inputPct;
            }
            finally
            {
                HidNative.HidD_FreePreparsedData(preparsed);
            }
        }
        catch
        {
            // Device refused descriptor/feature read; skip quietly.
        }

        return null;
    }

    private static int? TryReadFromReportType(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        IntPtr preparsed,
        ushort valueCapsCount,
        ushort reportLength,
        HidNative.HIDP_REPORT_TYPE reportType,
        out bool foundBatteryUsage)
    {
        foundBatteryUsage = false;
        if (valueCapsCount == 0 || reportLength == 0)
            return null;

        var capsArr = new HidNative.HIDP_VALUE_CAPS[valueCapsCount];
        ushort len = valueCapsCount;
        if (HidNative.HidP_GetValueCaps(reportType, capsArr, ref len, preparsed) != HidNative.HIDP_STATUS_SUCCESS)
            return null;

        for (int i = 0; i < len; i++)
        {
            var vc = capsArr[i];
            if (vc.IsRange)
                continue;

            bool isBatteryUsage =
                (vc.UsagePage == UsagePageGenericDevice && vc.Usage == UsageBatteryStrength) ||
                (vc.UsagePage == UsagePageBatterySystem && (vc.Usage == UsageRemainingCapacity || vc.Usage == UsageAbsoluteSoc));

            if (!isBatteryUsage)
                continue;

            foundBatteryUsage = true;

            var report = new byte[reportLength];
            report[0] = vc.ReportID;

            bool ok = reportType == HidNative.HIDP_REPORT_TYPE.HidP_Feature
                ? HidNative.HidD_GetFeature(handle, report, (uint)report.Length)
                : HidNative.HidD_GetInputReport(handle, report, (uint)report.Length);

            if (!ok)
                continue;

            uint status = HidNative.HidP_GetUsageValue(
                reportType,
                vc.UsagePage,
                vc.LinkCollection,
                vc.Usage,
                out uint rawValue,
                preparsed,
                report,
                (uint)report.Length);

            if (status != HidNative.HIDP_STATUS_SUCCESS)
                continue;

            int min = vc.LogicalMin;
            int max = vc.LogicalMax > vc.LogicalMin ? vc.LogicalMax : 100;
            if (max <= 0)
                continue;

            double normalized = ((double)rawValue - min) / (max - min) * 100.0;
            int percent = (int)Math.Clamp(Math.Round(normalized), 0, 100);
            return percent;
        }

        return null;
    }

    public void Dispose()
    {
    }
}
