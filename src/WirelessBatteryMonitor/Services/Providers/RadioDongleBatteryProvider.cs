using System.IO;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Providers.Parsers;

namespace WirelessBatteryMonitor.Services.Providers;

/// <summary>
/// Discovers and queries 2.4 GHz radio-dongle wireless peripherals (mice, keyboards, headsets)
/// across Razer, SteelSeries, Corsair, HyperX, and generic 2.4 GHz wireless receivers (Compx, Nordic,
/// Telink, Rapoo, Lamzu, VGN/VXE, Ajazz, Attack Shark, Keychron 2.4G, Royal Kludge, Ardor, etc.).
/// Strictly excludes purely wired USB devices.
/// </summary>
internal sealed class RadioDongleBatteryProvider : IDeviceProvider
{
    public string Name => "2.4 GHz Radio Dongles";

    public Task<IReadOnlyList<DeviceReading>> PollAsync(CancellationToken cancellationToken)
        => PollInternalAsync(cancellationToken);

    private static async Task<IReadOnlyList<DeviceReading>> PollInternalAsync(CancellationToken ct)
    {
        var results = new List<DeviceReading>();
        var hidDevices = await Task.Run(HidNative.EnumerateHidDevices, ct);

        // Group HID collections by physical USB ContainerId (or VID:PID:Serial)
        var groups = hidDevices
            .Where(d => d.VendorId != 0 && d.ProductId != 0 &&
                        !d.DevicePath.Contains("00001124-", StringComparison.OrdinalIgnoreCase) &&
                        !d.DevicePath.Contains("bthle", StringComparison.OrdinalIgnoreCase) &&
                        d.VendorId != LogitechHidppParser.LogitechVendorId &&
                        !PlayStationReportParser.IsDualShock4(d.VendorId, d.ProductId) &&
                        !PlayStationReportParser.IsDualSense(d.VendorId, d.ProductId) &&
                        !SwitchReportParser.IsSwitchController(d.VendorId, d.ProductId))
            .GroupBy(d => d.ContainerId?.ToString("N") ?? $"{d.VendorId:x4}:{d.ProductId:x4}:{d.SerialNumber}");

        foreach (var grp in groups)
        {
            if (ct.IsCancellationRequested) break;

            var list = grp.ToList();
            var primary = list[0];
            string? bestProduct = list.Select(x => x.ProductName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            string? bestMfg = list.Select(x => x.ManufacturerName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));

            if (!RadioDongleParsers.IsRadio24GhzPeripheral(primary.VendorId, primary.ProductId, bestProduct, bestMfg))
                continue;

            // Classify peripheral type across all collections in this dongle container
            DeviceType devType = ClassifyGroup(list, bestProduct);
            string displayName = BuildFriendlyName(primary.VendorId, primary.ProductId, bestProduct, bestMfg, devType);

            ParsedBattery battery = default;
            string providerLabel = "Радиоканал 2.4 ГГц";

            // Try verified read-only brand battery protocols
            if (primary.VendorId == RadioDongleParsers.RazerVid)
            {
                battery = TryReadRazerBattery(list);
                if (battery.IsValid) providerLabel = "Razer 2.4 GHz HID";
            }
            else if (primary.VendorId == RadioDongleParsers.SteelSeriesVid)
            {
                battery = await TryReadSteelSeriesBatteryAsync(list, ct);
                if (battery.IsValid) providerLabel = "SteelSeries 2.4 GHz HID";
            }
            else if (primary.VendorId == RadioDongleParsers.CorsairVid)
            {
                battery = await TryReadCorsairBatteryAsync(list, ct);
                if (battery.IsValid) providerLabel = "Corsair 2.4 GHz HID";
            }
            else if (primary.VendorId is RadioDongleParsers.HyperXKingstonVid or RadioDongleParsers.HyperXHpVid)
            {
                battery = await TryReadHyperXBatteryAsync(list, ct);
                if (battery.IsValid) providerLabel = "HyperX 2.4 GHz HID";
            }
            else if (RadioDongleParsers.IsCompxOrLamzuFamily(primary.VendorId, bestProduct, bestMfg))
            {
                var (lamzuBatt, matchedProtocol) = await TryReadCompxOrLamzuBatteryAsync(list, ct);
                if (lamzuBatt.IsValid)
                {
                    battery = lamzuBatt;
                    providerLabel = matchedProtocol;
                }
            }

            string fallbackId = primary.ContainerId.HasValue
                ? $"radio24:{primary.VendorId:x4}:{primary.ProductId:x4}:{primary.ContainerId.Value:N}"
                : $"radio24:{primary.VendorId:x4}:{primary.ProductId:x4}:{primary.SerialNumber ?? "0"}";

            results.Add(new DeviceReading
            {
                ProviderName = providerLabel,
                FallbackId = fallbackId,
                ContainerId = primary.ContainerId,
                VendorId = primary.VendorId,
                ProductId = primary.ProductId,
                SerialNumber = primary.SerialNumber,
                Name = displayName,
                NamePriority = 65,
                DeviceType = devType,
                ConnectionType = ConnectionType.Radio24Ghz,
                BatteryPercent = battery.IsValid ? battery.Percent : null,
                BatteryStatus = battery.IsValid ? battery.Status : BatteryStatus.Unknown,
                BatteryConfidence = battery.IsValid ? 95 : 0,
                IsConnected = true
            });
        }

        return results;
    }

    private static ParsedBattery TryReadRazerBattery(List<HidNative.HidDeviceInfo> interfaces)
    {
        // Razer control interface exposes 91-byte Feature Report (FeatureReportLength == 91)
        var ctrl = interfaces.FirstOrDefault(x => x.FeatureReportLength == 91)
                   ?? interfaces.FirstOrDefault(x => x.UsagePage >= 0xFF00 && x.FeatureReportLength >= 90);
        if (ctrl is null)
            return default;

        try
        {
            using var handle = HidNative.CreateFile(
                ctrl.DevicePath,
                0,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero,
                HidNative.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid) return default;

            foreach (byte txId in new byte[] { 0x1F, 0x3F })
            {
                var battReq = RadioDongleParsers.BuildRazerFeatureRequest(0x07, 0x80, txId);
                if (!HidNative.HidD_SetFeature(handle, battReq, (uint)battReq.Length))
                    continue;

                Thread.Sleep(45);
                var battResp = new byte[91];
                if (!HidNative.HidD_GetFeature(handle, battResp, (uint)battResp.Length))
                    continue;

                var chargeResp = new byte[91];
                var chargeReq = RadioDongleParsers.BuildRazerFeatureRequest(0x07, 0x84, txId);
                if (HidNative.HidD_SetFeature(handle, chargeReq, (uint)chargeReq.Length))
                {
                    Thread.Sleep(40);
                    HidNative.HidD_GetFeature(handle, chargeResp, (uint)chargeResp.Length);
                }

                var parsed = RadioDongleParsers.ParseRazerBatteryResponse(battResp, chargeResp);
                if (parsed.IsValid)
                    return parsed;
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"Razer 2.4G battery query warning: {ex.Message}");
        }

        return default;
    }

    private static async Task<ParsedBattery> TryReadSteelSeriesBatteryAsync(List<HidNative.HidDeviceInfo> interfaces, CancellationToken ct)
    {
        var vendorIfaces = interfaces
            .Where(x => x.UsagePage >= 0xFF00 && x.OutputReportLength >= 32 && x.InputReportLength >= 16)
            .Take(2);

        foreach (var iface in vendorIfaces)
        {
            // Try Arctis 7+ / Nova 7 ([0x00, 0xB0]) then Arctis 7 / Pro ([0x06, 0x18])
            var rNova = await SendReadOnlyVendorQueryAsync(iface, [0x00, 0xB0], ct);
            if (rNova is not null)
            {
                var p = RadioDongleParsers.ParseSteelSeriesNovaResponse(rNova);
                if (p.IsValid) return p;
            }

            var r7 = await SendReadOnlyVendorQueryAsync(iface, [0x06, 0x18], ct);
            if (r7 is not null)
            {
                var p = RadioDongleParsers.ParseSteelSeriesArctis7Response(r7);
                if (p.IsValid) return p;
            }
        }

        return default;
    }

    private static async Task<ParsedBattery> TryReadCorsairBatteryAsync(List<HidNative.HidDeviceInfo> interfaces, CancellationToken ct)
    {
        var vendorIfaces = interfaces
            .Where(x => x.UsagePage >= 0xFF00 && x.OutputReportLength >= 32 && x.InputReportLength >= 16)
            .Take(2);

        foreach (var iface in vendorIfaces)
        {
            var rVoid = await SendReadOnlyVendorQueryAsync(iface, [0xC9, 0x64], ct);
            if (rVoid is not null)
            {
                var p = RadioDongleParsers.ParseCorsairVoidResponse(rVoid);
                if (p.IsValid) return p;
            }

            var rSlip = await SendReadOnlyVendorQueryAsync(iface, [0x02, 0x09, 0x01, 0x0F], ct);
            if (rSlip is not null)
            {
                var p = RadioDongleParsers.ParseCorsairSlipstreamResponse(rSlip);
                if (p.IsValid) return p;
            }
        }

        return default;
    }

    private static async Task<ParsedBattery> TryReadHyperXBatteryAsync(List<HidNative.HidDeviceInfo> interfaces, CancellationToken ct)
    {
        var vendorIfaces = interfaces
            .Where(x => x.UsagePage >= 0xFF00 && x.OutputReportLength >= 20 && x.InputReportLength >= 16)
            .Take(2);

        foreach (var iface in vendorIfaces)
        {
            var rAlpha = await SendReadOnlyVendorQueryAsync(iface, [0x21, 0xBB, 0x0B], ct);
            if (rAlpha is not null)
            {
                var p = RadioDongleParsers.ParseHyperXCloudAlphaResponse(rAlpha);
                if (p.IsValid) return p;
            }

            var rC2 = await SendReadOnlyVendorQueryAsync(iface, [0x06, 0xFF, 0xBB, 0x02], ct);
            if (rC2 is not null)
            {
                var p = RadioDongleParsers.ParseHyperXCloud2WirelessResponse(rC2);
                if (p.IsValid) return p;
            }
        }

        return default;
    }

    private static async Task<(ParsedBattery Battery, string ProtocolLabel)> TryReadCompxOrLamzuBatteryAsync(
        List<HidNative.HidDeviceInfo> interfaces,
        CancellationToken ct)
    {
        // Order vendor collections: CompX (0xFF02/0xFF05) and Lamzu Aurora (0xFFFF/0xFF00+) first
        var vendorIfaces = interfaces
            .Where(x => x.UsagePage >= 0xFF00)
            .OrderByDescending(x => x.UsagePage is 0xFF02 or 0xFF05 or 0xFFFF)
            .ThenByDescending(x => x.FeatureReportLength is 64 or 65 || (x.OutputReportLength == 17 && x.InputReportLength == 17))
            .ToList();

        // 1. Try Lamzu Aurora 64/65-byte Feature Report protocol (Maya X, Paro, Inca, Thorn Fnatic, 8K dongles)
        foreach (var iface in vendorIfaces.Where(x => x.FeatureReportLength is 64 or 65))
        {
            if (ct.IsCancellationRequested) break;

            var parsed = TryReadLamzuAuroraFeature(iface);
            if (parsed.IsValid)
                return (parsed, "Lamzu Aurora 2.4 GHz HID");
        }

        // 2. Try CompX CX52850 17-byte Report ID 0x08 / OP 0x04 protocol (Lamzu Atlantis/Thorn/Maya 4K, VXE, VGN, ATK, Darmoshark, Attack Shark, Ardor)
        var compxReq = RadioDongleParsers.BuildCompxBatteryRequest();
        foreach (var iface in vendorIfaces.Where(x => x.OutputReportLength == 17 && x.InputReportLength == 17))
        {
            if (ct.IsCancellationRequested) break;

            var resp = await SendReadOnlyVendorQueryAsync(
                iface,
                compxReq,
                ct,
                responseMatcher: r => r.Length >= 10 && r[0] == 0x08 && r[1] == 0x04);

            if (resp is not null)
            {
                var parsed = RadioDongleParsers.ParseCompxBatteryResponse(resp);
                if (parsed.IsValid)
                    return (parsed, "CompX / Lamzu 2.4 GHz HID");
            }
        }

        // 3. Fallback: CompX 17-byte Feature Report variant
        foreach (var iface in vendorIfaces.Where(x => x.FeatureReportLength == 17))
        {
            if (ct.IsCancellationRequested) break;

            var parsed = TryReadCompxFeature(iface, compxReq);
            if (parsed.IsValid)
                return (parsed, "CompX / Lamzu 2.4 GHz HID");
        }

        // 4. Fallback: Lamzu Aurora 64/65-byte Interrupt Output/Input report variant
        foreach (var iface in vendorIfaces.Where(x => x.OutputReportLength is 64 or 65 && x.InputReportLength is 64 or 65))
        {
            if (ct.IsCancellationRequested) break;

            foreach (bool unprefixed in new[] { false, true })
            {
                var req = RadioDongleParsers.BuildLamzuAuroraBatteryRequest(iface.OutputReportLength, unprefixed);
                var resp = await SendReadOnlyVendorQueryAsync(
                    iface,
                    req,
                    ct,
                    responseMatcher: r => RadioDongleParsers.ParseLamzuAuroraBatteryResponse(r).IsValid);

                if (resp is not null)
                {
                    var parsed = RadioDongleParsers.ParseLamzuAuroraBatteryResponse(resp);
                    if (parsed.IsValid)
                        return (parsed, "Lamzu Aurora 2.4 GHz HID");
                }
            }
        }

        return (default, "Радиоканал 2.4 ГГц");
    }

    private static ParsedBattery TryReadLamzuAuroraFeature(HidNative.HidDeviceInfo iface)
    {
        try
        {
            using var handle = HidNative.CreateFile(
                iface.DevicePath,
                0,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero,
                HidNative.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid) return default;

            int len = iface.FeatureReportLength;
            foreach (bool unprefixed in new[] { false, true })
            {
                var req = RadioDongleParsers.BuildLamzuAuroraBatteryRequest(len, unprefixed);
                if (!HidNative.HidD_SetFeature(handle, req, (uint)req.Length))
                    continue;

                Thread.Sleep(45);

                var resp = new byte[len];
                resp[0] = 0x00;
                if (!HidNative.HidD_GetFeature(handle, resp, (uint)resp.Length))
                    continue;

                var parsed = RadioDongleParsers.ParseLamzuAuroraBatteryResponse(resp);
                if (parsed.IsValid)
                    return parsed;
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"Lamzu Aurora 2.4G battery query warning: {ex.Message}");
        }

        return default;
    }

    private static ParsedBattery TryReadCompxFeature(HidNative.HidDeviceInfo iface, byte[] compxReq)
    {
        try
        {
            using var handle = HidNative.CreateFile(
                iface.DevicePath,
                0,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero,
                HidNative.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid) return default;

            if (!HidNative.HidD_SetFeature(handle, compxReq, (uint)compxReq.Length))
                return default;

            Thread.Sleep(40);

            var resp = new byte[iface.FeatureReportLength];
            resp[0] = 0x08;
            if (!HidNative.HidD_GetFeature(handle, resp, (uint)resp.Length))
                return default;

            return RadioDongleParsers.ParseCompxBatteryResponse(resp);
        }
        catch
        {
            return default;
        }
    }

    private static async Task<byte[]?> SendReadOnlyVendorQueryAsync(
        HidNative.HidDeviceInfo iface,
        byte[] payloadPrefix,
        CancellationToken ct,
        Func<byte[], bool>? responseMatcher = null)
    {
        try
        {
            using var rh = HidNative.CreateFile(iface.DevicePath, HidNative.GENERIC_READ, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING, HidNative.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            using var wh = HidNative.CreateFile(iface.DevicePath, HidNative.GENERIC_WRITE, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING, HidNative.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (rh.IsInvalid || wh.IsInvalid) return null;

            using var rStream = new FileStream(rh, FileAccess.Read, iface.InputReportLength, isAsync: true);
            using var wStream = new FileStream(wh, FileAccess.Write, iface.OutputReportLength, isAsync: true);

            var req = new byte[iface.OutputReportLength];
            for (int i = 0; i < payloadPrefix.Length && i < req.Length; i++)
                req[i] = payloadPrefix[i];

            var resp = new byte[iface.InputReportLength];
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(240);

            var readTask = rStream.ReadAsync(resp, 0, resp.Length, cts.Token);
            await wStream.WriteAsync(req, 0, req.Length, cts.Token);

            while (!cts.IsCancellationRequested)
            {
                int n = await readTask;
                if (n > 0)
                {
                    var packet = resp[..n];
                    if (responseMatcher is null || responseMatcher(packet))
                        return packet;
                }

                readTask = rStream.ReadAsync(resp, 0, resp.Length, cts.Token);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static DeviceType ClassifyGroup(List<HidNative.HidDeviceInfo> list, string? productName)
    {
        var byName = DeviceClassifier.Classify(productName);
        if (byName != DeviceType.Other)
            return byName;

        if (list.Any(x => x.UsagePage == 0x01 && x.Usage is 0x04 or 0x05)) return DeviceType.Gamepad;
        if (list.Any(x => x.UsagePage == 0x0C && x.Usage == 0x01) &&
            !list.Any(x => x.UsagePage == 0x01 && x.Usage is 0x02 or 0x06)) return DeviceType.Headphones;
        if (list.Any(x => x.UsagePage == 0x01 && x.Usage == 0x02) &&
            !list.Any(x => x.UsagePage == 0x01 && x.Usage == 0x06)) return DeviceType.Mouse;
        if (list.Any(x => x.UsagePage == 0x01 && x.Usage == 0x06)) return DeviceType.Keyboard;
        if (list.Any(x => x.UsagePage == 0x01 && x.Usage == 0x02)) return DeviceType.Mouse;

        return DeviceType.Other;
    }

    private static string BuildFriendlyName(ushort vid, ushort pid, string? productName, string? mfg, DeviceType type)
    {
        if (!string.IsNullOrWhiteSpace(productName))
            return productName.Trim();

        string brand = vid switch
        {
            RadioDongleParsers.RazerVid => "Razer",
            RadioDongleParsers.SteelSeriesVid => "SteelSeries",
            RadioDongleParsers.CorsairVid => "Corsair",
            RadioDongleParsers.HyperXKingstonVid or RadioDongleParsers.HyperXHpVid => "HyperX",
            RadioDongleParsers.LamzuAuroraVid1 or RadioDongleParsers.LamzuAuroraVid2 => "Lamzu",
            0x24AE => "Rapoo",
            0x3434 => "Keychron",
            _ => !string.IsNullOrWhiteSpace(mfg) ? mfg.Trim() : "2.4G"
        };

        return $"{brand} {type.ToRussianLabel()}";
    }

    public void Dispose()
    {
    }
}
