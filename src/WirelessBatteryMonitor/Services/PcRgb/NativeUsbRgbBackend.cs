using WirelessBatteryMonitor.Localization;
using System.Collections.Concurrent;
using Microsoft.Win32.SafeHandles;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Services.PcRgb;

/// <summary>
/// Built-in direct USB HID backend for common PC motherboard &amp; ARGB fan controllers
/// (ASUS Aura USB, Gigabyte RGB Fusion 2.0 USB, Razer Chroma ARGB Controller, NZXT RGB &amp; Fan Controller)
/// PLUS comprehensive USB RGB controller identification for PC diagnostics.
/// Automatically yields to OpenRGB SDK whenever OpenRGB owns the same controller so two drivers never conflict.
/// </summary>
public sealed class NativeUsbRgbBackend : IDisposable
{
    private enum NativeProtocol
    {
        IdentifyOnly = 0,
        AsusAuraUsb = 1,
        GigabyteFusion2Usb = 2,
        RazerChromaArgb = 3,
        NzxtRgbController = 4
    }

    private sealed record KnownUsbRgbSpec(
        ushort Vid,
        ushort Pid,
        string Vendor,
        string ModelName,
        PcRgbDeviceCategory Category,
        NativeProtocol Protocol,
        int DefaultLedCount,
        ushort PreferredUsagePage = 0);

    private sealed class BoundHidController : IDisposable
    {
        public required PcRgbDeviceDescriptor Descriptor { get; init; }
        public required KnownUsbRgbSpec Spec { get; init; }
        public required string DevicePath { get; init; }
        public required ushort OutputReportLength { get; init; }
        public required ushort FeatureReportLength { get; init; }
        public SafeFileHandle? Handle { get; set; }
        public bool Initialized { get; set; }

        public void Dispose()
        {
            try { Handle?.Dispose(); } catch { }
            Handle = null;
        }
    }

    private static readonly KnownUsbRgbSpec[] KnownSpecs =
    [
        // ASUS Aura Motherboard & Terminal USB HID Controllers
        new(0x0B05, 0x18F3, "ASUS", "ASUS Aura Motherboard (USB)", PcRgbDeviceCategory.Motherboard, NativeProtocol.AsusAuraUsb, 20, 0xFF72),
        new(0x0B05, 0x1939, "ASUS", "ASUS Aura Motherboard Gen2 (USB)", PcRgbDeviceCategory.Motherboard, NativeProtocol.AsusAuraUsb, 24, 0xFF72),
        new(0x0B05, 0x19AF, "ASUS", "ASUS Aura Motherboard Gen3 (USB)", PcRgbDeviceCategory.Motherboard, NativeProtocol.AsusAuraUsb, 24, 0xFF72),
        new(0x0B05, 0x1867, "ASUS", "ASUS Aura Mainboard (USB)", PcRgbDeviceCategory.Motherboard, NativeProtocol.AsusAuraUsb, 16, 0xFF72),
        new(0x0B05, 0x1872, "ASUS", "ASUS Aura Mainboard (USB)", PcRgbDeviceCategory.Motherboard, NativeProtocol.AsusAuraUsb, 16, 0xFF72),
        new(0x0B05, 0x18A3, "ASUS", "ASUS ROG Aura Terminal", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.AsusAuraUsb, 24, 0xFF72),
        new(0x0B05, 0x18A5, "ASUS", "ASUS Aura Addressable Controller", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.AsusAuraUsb, 24, 0xFF72),
        new(0x0B05, 0x1A52, "ASUS", "ASUS Aura Motherboard (AM5/Z790)", PcRgbDeviceCategory.Motherboard, NativeProtocol.AsusAuraUsb, 24, 0xFF72),
        new(0x0B05, 0x1A53, "ASUS", "ASUS Aura Motherboard (USB)", PcRgbDeviceCategory.Motherboard, NativeProtocol.AsusAuraUsb, 24, 0xFF72),

        // Gigabyte RGB Fusion 2.0 ITE USB Controllers
        new(0x048D, 0x5702, "Gigabyte", "Gigabyte RGB Fusion 2.0 (IT5702)", PcRgbDeviceCategory.Motherboard, NativeProtocol.GigabyteFusion2Usb, 16, 0xFF89),
        new(0x048D, 0x8297, "Gigabyte", "Gigabyte RGB Fusion 2.0 (IT8297)", PcRgbDeviceCategory.Motherboard, NativeProtocol.GigabyteFusion2Usb, 16, 0xFF89),

        // Razer Chroma Addressable RGB Controller (6 ARGB channels for case fans/strips)
        new(0x1532, 0x0F1F, "Razer", "Razer Chroma Addressable RGB Controller", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.RazerChromaArgb, 30, 0x0001),

        // NZXT Hue 2 / RGB & Fan Controller / Smart Device V2 / Kraken
        new(0x1E71, 0x2001, "NZXT", "NZXT HUE 2 RGB Controller", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.NzxtRgbController, 24, 0xFF00),
        new(0x1E71, 0x2006, "NZXT", "NZXT Smart Device V2", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.NzxtRgbController, 24, 0xFF00),
        new(0x1E71, 0x2009, "NZXT", "NZXT RGB & Fan Controller", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.NzxtRgbController, 24, 0xFF00),
        new(0x1E71, 0x200B, "NZXT", "NZXT RGB & Fan Controller V2", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.NzxtRgbController, 24, 0xFF00),
        new(0x1E71, 0x200E, "NZXT", "NZXT RGB & Fan Controller (6-Ch)", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.NzxtRgbController, 24, 0xFF00),
        new(0x1E71, 0x2010, "NZXT", "NZXT RGB Controller", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.NzxtRgbController, 24, 0xFF00),
        new(0x1E71, 0x2011, "NZXT", "NZXT RGB & Fan Controller (2022)", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.NzxtRgbController, 24, 0xFF00),
        new(0x1E71, 0x2019, "NZXT", "NZXT RGB & Fan Controller (New)", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.NzxtRgbController, 24, 0xFF00),
        new(0x1E71, 0x2020, "NZXT", "NZXT RGB & Fan Controller", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.NzxtRgbController, 24, 0xFF00),

        // Identified PC RGB controllers (best driven through OpenRGB SDK for full per-channel/fan safety)
        new(0x1B1C, 0x0C0B, "Corsair", "Corsair Lighting Node PRO", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x1B1C, 0x0C1A, "Corsair", "Corsair Lighting Node CORE", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x1B1C, 0x0C10, "Corsair", "Corsair Commander PRO", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x1B1C, 0x0C1C, "Corsair", "Corsair Commander CORE", PcRgbDeviceCategory.Cooler, NativeProtocol.IdentifyOnly, 24),
        new(0x1B1C, 0x0C2A, "Corsair", "Corsair Commander CORE XT", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x1B1C, 0x0C32, "Corsair", "Corsair iCUE LINK System Hub", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x0CF2, 0x7750, "Lian Li", "Lian Li UNI HUB SL", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x0CF2, 0xA100, "Lian Li", "Lian Li UNI HUB SL V2", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x0CF2, 0xA101, "Lian Li", "Lian Li UNI HUB AL", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x0CF2, 0xA102, "Lian Li", "Lian Li UNI HUB SL-INF", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x0CF2, 0xA103, "Lian Li", "Lian Li UNI HUB AL V2", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x0CF2, 0xA104, "Lian Li", "Lian Li UNI HUB TL", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x2516, 0x0129, "Cooler Master", "Cooler Master ARGB Controller", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x2516, 0x0149, "Cooler Master", "Cooler Master ARGB Gen 2 A1", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x2516, 0x0173, "Cooler Master", "Cooler Master ARGB Gen 2 Hub", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x26CE, 0x01A2, "ASRock", "ASRock Polychrome RGB (USB)", PcRgbDeviceCategory.Motherboard, NativeProtocol.IdentifyOnly, 16),
        new(0x264A, 0x1FA5, "Thermaltake", "Thermaltake Riing Plus Controller", PcRgbDeviceCategory.FansAndArgb, NativeProtocol.IdentifyOnly, 24),
        new(0x3633, 0x0001, "DeepCool", "DeepCool ARGB/LCD Controller", PcRgbDeviceCategory.Cooler, NativeProtocol.IdentifyOnly, 20)
    ];

    private readonly ConcurrentDictionary<string, BoundHidController> _bound = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public IReadOnlyList<string> AuditUsbRgbControllers()
    {
        var found = new List<string>();
        try
        {
            var hidDevices = HidNative.GetCachedHidDevices(maxAgeSeconds: 15);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var dev in hidDevices)
            {
                if (dev.UsagePage == 0x0059)
                {
                    string key = $"LAMP:{dev.VendorId:X4}:{dev.ProductId:X4}";
                    if (seen.Add(key))
                    {
                        string title = !string.IsNullOrWhiteSpace(dev.ProductName)
                            ? dev.ProductName
                            : $"HID LampArray ({dev.VendorId:X4}:{dev.ProductId:X4})";
                        found.Add($"{title} [HID LampArray]");
                    }
                    continue;
                }

                // MSI Mystic Light USB motherboards (VID 0x1462 or 0x0DB0, PID 0x7xxx)
                if ((dev.VendorId == 0x1462 || dev.VendorId == 0x0DB0) && (dev.ProductId & 0xF000) == 0x7000)
                {
                    string key = $"MSI:{dev.VendorId:X4}:{dev.ProductId:X4}";
                    if (seen.Add(key))
                    {
                        string title = !string.IsNullOrWhiteSpace(dev.ProductName)
                            ? dev.ProductName
                            : $"MSI Mystic Light (MS-{dev.ProductId:X4})";
                        found.Add($"{title} [USB {dev.VendorId:X4}:{dev.ProductId:X4}]");
                    }
                    continue;
                }

                var spec = KnownSpecs.FirstOrDefault(s => s.Vid == dev.VendorId && s.Pid == dev.ProductId);
                if (spec is not null)
                {
                    string key = $"{spec.Vid:X4}:{spec.Pid:X4}";
                    if (seen.Add(key))
                    {
                        string tag = spec.Protocol == NativeProtocol.IdentifyOnly ? UiText.Get("через OpenRGB") : UiText.Get("прямое USB + OpenRGB");
                        found.Add($"{spec.ModelName} [{key} · {tag}]");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"USB RGB audit warning: {ex.Message}");
        }

        return found;
    }

    public IReadOnlyList<PcRgbDeviceDescriptor> DiscoverDirectControllableDevices()
    {
        var results = new List<PcRgbDeviceDescriptor>();
        if (_disposed) return results;

        try
        {
            var hidDevices = HidNative.GetCachedHidDevices(maxAgeSeconds: 15);
            var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var spec in KnownSpecs.Where(s => s.Protocol != NativeProtocol.IdentifyOnly))
            {
                var candidates = hidDevices
                    .Where(h => h.VendorId == spec.Vid && h.ProductId == spec.Pid)
                    .OrderByDescending(h => spec.PreferredUsagePage != 0 && h.UsagePage == spec.PreferredUsagePage)
                    .ThenByDescending(h => h.OutputReportLength >= 64 || h.FeatureReportLength >= 64)
                    .ToList();

                if (candidates.Count == 0) continue;

                // Deduplicate per physical controller (VID:PID + serial/container)
                var chosen = candidates[0];
                string serialPart = !string.IsNullOrWhiteSpace(chosen.SerialNumber)
                    ? chosen.SerialNumber.Trim()
                    : chosen.ContainerId?.ToString("N")[..8] ?? "0";
                string stableId = $"hid:{spec.Vid:X4}:{spec.Pid:X4}:{serialPart}";

                activeIds.Add(stableId);

                string displayName = !string.IsNullOrWhiteSpace(chosen.ProductName)
                    ? chosen.ProductName.Trim()
                    : spec.ModelName;

                var desc = new PcRgbDeviceDescriptor
                {
                    Id = stableId,
                    Backend = PcRgbBackendKind.NativeUsbHid,
                    Category = spec.Category,
                    Name = displayName,
                    Vendor = spec.Vendor,
                    Description = UiText.Format("Прямой USB HID · {0:X4}:{1:X4}", spec.Vid, spec.Pid),
                    Location = chosen.DevicePath,
                    LedCount = spec.DefaultLedCount,
                    Zones =
                    [
                        new PcRgbZoneInfo(0, UiText.Get("ARGB каналы / подсветка"), 0, spec.DefaultLedCount, 1, spec.DefaultLedCount, 1)
                    ],
                    HardwareModes = Array.Empty<PcRgbHardwareModeInfo>(),
                    ActiveHardwareModeIndex = 0,
                    SupportsDirectMode = true,
                    SupportsHardwareModes = false,
                    SupportsSaveToFlash = false,
                    OpenRgbIndex = -1,
                    NativeId = stableId,
                    UsbVendorId = spec.Vid,
                    UsbProductId = spec.Pid
                };

                _bound.AddOrUpdate(
                    stableId,
                    _ => new BoundHidController
                    {
                        Descriptor = desc,
                        Spec = spec,
                        DevicePath = chosen.DevicePath,
                        OutputReportLength = chosen.OutputReportLength,
                        FeatureReportLength = chosen.FeatureReportLength
                    },
                    (_, existing) =>
                    {
                        if (!string.Equals(existing.DevicePath, chosen.DevicePath, StringComparison.OrdinalIgnoreCase))
                        {
                            existing.Dispose();
                            return new BoundHidController
                            {
                                Descriptor = desc,
                                Spec = spec,
                                DevicePath = chosen.DevicePath,
                                OutputReportLength = chosen.OutputReportLength,
                                FeatureReportLength = chosen.FeatureReportLength
                            };
                        }
                        return existing;
                    });

                results.Add(desc);
            }

            foreach (string id in _bound.Keys.ToArray())
            {
                if (!activeIds.Contains(id) && _bound.TryRemove(id, out var old))
                    old.Dispose();
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"Native USB RGB discovery warning: {ex.Message}");
        }

        return results;
    }

    public bool TryApplyColors(string deviceId, ReadOnlySpan<PcRgbColor> colors)
    {
        if (_disposed || colors.Length == 0 || !_bound.TryGetValue(deviceId, out var ctrl))
            return false;

        try
        {
            if (ctrl.Handle is null || ctrl.Handle.IsInvalid || ctrl.Handle.IsClosed)
            {
                ctrl.Handle = HidNative.OpenHidOverlapped(ctrl.DevicePath, writeAccess: true);
                ctrl.Initialized = false;
                if (ctrl.Handle.IsInvalid)
                {
                    ctrl.Handle.Dispose();
                    ctrl.Handle = null;
                    return false;
                }
            }

            return ctrl.Spec.Protocol switch
            {
                NativeProtocol.AsusAuraUsb => SendAsusAuraUsb(ctrl, colors),
                NativeProtocol.GigabyteFusion2Usb => SendGigabyteFusion2(ctrl, colors),
                NativeProtocol.RazerChromaArgb => SendRazerChromaArgb(ctrl, colors),
                NativeProtocol.NzxtRgbController => SendNzxtRgb(ctrl, colors),
                _ => false
            };
        }
        catch
        {
            ctrl.Dispose();
            return false;
        }
    }

    private static bool SendAsusAuraUsb(BoundHidController ctrl, ReadOnlySpan<PcRgbColor> colors)
    {
        if (ctrl.Handle is null) return false;
        int reportLen = Math.Max(65, (int)ctrl.OutputReportLength);
        var buf = new byte[reportLen];

        // Put fixed & addressable headers into Direct Mode once
        if (!ctrl.Initialized)
        {
            buf[0] = 0xEC;
            buf[1] = 0x35;
            buf[2] = 0x00; // mainboard fixed zone
            buf[3] = 0x00;
            buf[4] = 0x00;
            buf[5] = 0xFF; // Direct mode
            HidNative.WriteWithTimeout(ctrl.Handle, buf, 40);
            ctrl.Initialized = true;
        }

        // Send direct color frame (up to 20 RGB LEDs per 65-byte packet, followed by commit)
        Array.Clear(buf);
        int count = Math.Min(colors.Length, Math.Min(20, (reportLen - 5) / 3));
        buf[0] = 0xEC;
        buf[1] = 0x40;
        buf[2] = 0x80; // commit flag set
        buf[3] = 0x00; // start LED index
        buf[4] = (byte)count;
        for (int i = 0; i < count; i++)
        {
            buf[5 + i * 3] = colors[i].R;
            buf[6 + i * 3] = colors[i].G;
            buf[7 + i * 3] = colors[i].B;
        }

        return HidNative.WriteWithTimeout(ctrl.Handle, buf, 40);
    }

    private static bool SendGigabyteFusion2(BoundHidController ctrl, ReadOnlySpan<PcRgbColor> colors)
    {
        if (ctrl.Handle is null) return false;
        int reportLen = Math.Max(64, (int)ctrl.FeatureReportLength);
        var buf = new byte[reportLen];

        // Apply color to primary onboard & ARGB headers (0x20..0x27) then commit (0x28)
        var primary = colors[0];
        bool anyOk = false;
        for (byte hdr = 0x20; hdr <= 0x27; hdr++)
        {
            var c = colors[(hdr - 0x20) % colors.Length];
            Array.Clear(buf);
            buf[0] = 0xCC;
            buf[1] = hdr;
            buf[2] = (byte)(1 << (hdr - 0x20));
            buf[11] = 0x01; // static/direct
            buf[12] = 0x64; // max brightness (already scaled in RGB)
            buf[14] = c.B;
            buf[15] = c.G;
            buf[16] = c.R;
            if (HidNative.HidD_SetFeature(ctrl.Handle, buf, (uint)buf.Length))
                anyOk = true;
        }

        if (anyOk)
        {
            Array.Clear(buf);
            buf[0] = 0xCC;
            buf[1] = 0x28;
            buf[2] = 0xFF;
            HidNative.HidD_SetFeature(ctrl.Handle, buf, (uint)buf.Length);
        }

        _ = primary;
        return anyOk;
    }

    private static bool SendRazerChromaArgb(BoundHidController ctrl, ReadOnlySpan<PcRgbColor> colors)
    {
        if (ctrl.Handle is null) return false;
        // Standard Razer 91-byte Feature Report (Report ID 0x00 + 90-byte Razer protocol struct)
        var report = new byte[91];
        bool anyOk = false;

        // Update 6 ARGB channels (LED IDs 0x1A..0x1F) with up to 15 LEDs per packet
        int ledsPerChannel = Math.Min(15, colors.Length);
        for (byte ch = 0; ch < 6; ch++)
        {
            Array.Clear(report);
            report[0] = 0x00; // Report ID
            report[1] = 0x00; // Status
            report[2] = 0x1F; // Transaction ID
            report[6] = (byte)(5 + ledsPerChannel * 3); // Data size
            report[7] = 0x0F; // Command class: Extended Matrix
            report[8] = 0x03; // Command ID: Set Custom Frame
            report[9] = 0x01; // Varstore = NOSTORE
            report[10] = (byte)(0x1A + ch); // ARGB Channel 1..6
            report[11] = 0x00; // Start col
            report[12] = (byte)(ledsPerChannel - 1); // Stop col
            for (int i = 0; i < ledsPerChannel; i++)
            {
                var c = colors[(ch * 4 + i) % colors.Length];
                report[14 + i * 3] = c.R;
                report[15 + i * 3] = c.G;
                report[16 + i * 3] = c.B;
            }

            byte crc = 0;
            for (int i = 3; i < 89; i++)
                crc ^= report[i];
            report[89] = crc;

            if (HidNative.HidD_SetFeature(ctrl.Handle, report, (uint)report.Length))
                anyOk = true;
        }

        return anyOk;
    }

    private static bool SendNzxtRgb(BoundHidController ctrl, ReadOnlySpan<PcRgbColor> colors)
    {
        if (ctrl.Handle is null) return false;
        int reportLen = Math.Max(65, (int)ctrl.OutputReportLength);
        var buf = new byte[reportLen];

        int count = Math.Min(colors.Length, Math.Min(20, (reportLen - 5) / 3));
        bool anyOk = false;

        // NZXT Hue 2 / RGB & Fan Controller direct GRB packet across primary ARGB channels (1..2)
        for (byte channelMask = 1; channelMask <= 2; channelMask++)
        {
            Array.Clear(buf);
            buf[0] = 0x22;
            buf[1] = 0x10;
            buf[2] = channelMask;
            buf[3] = 0x00;
            for (int i = 0; i < count; i++)
            {
                var c = colors[i];
                // NZXT uses GRB byte order
                buf[4 + i * 3] = c.G;
                buf[5 + i * 3] = c.R;
                buf[6 + i * 3] = c.B;
            }

            if (HidNative.WriteWithTimeout(ctrl.Handle, buf, 40))
                anyOk = true;
        }

        return anyOk;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var kv in _bound)
            kv.Value.Dispose();
        _bound.Clear();
    }
}
