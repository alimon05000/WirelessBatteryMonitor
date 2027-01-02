using WirelessBatteryMonitor.Localization;
using System.IO;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Providers.Parsers;

namespace WirelessBatteryMonitor.Services.Providers;

/// <summary>
/// Universal 2.4 GHz radio-dongle wireless peripheral provider covering:
/// - Lamzu (Aurora 64/65-byte 0x83 &amp; CompX 17-byte 0x08/0x04)
/// - AULA / MCHOSE / CompX 2.4G keyboards (Report ID 0x13 / Command 0x4A)
/// - MCHOSE Realtek mice (Inverted Feature Report 0x11)
/// - 8BitDo controllers &amp; 2.4G receivers / docks (0x81 config + 0x01 input report)
/// - Razer (90-byte feature report), SteelSeries (Arctis/Nova), Corsair (Void/Slipstream),
///   HyperX (Cloud Alpha / Cloud II Wireless), ASUS ROG (0x12 0x07), Keychron (0xA4 / 0x52)
/// - Universal safe read-only OEM probe chain for any CompX/Aurora/QMK rebranded 2.4 GHz dongle.
/// Strictly excludes purely wired USB peripherals.
/// </summary>
internal sealed class RadioDongleBatteryProvider : IDeviceProvider
{
    private readonly Dictionary<string, CachedRadioReading> _idleCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _lastProbeAttemptMs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RadioDongleParsers.RongyuanSlotStatus> _rongyuanCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loggedSonixDiagKeys = new(StringComparer.OrdinalIgnoreCase);
    private int _evisionSequence;

    public string Name => "2.4 GHz Radio Dongles";

    public Task<IReadOnlyList<DeviceReading>> PollAsync(CancellationToken cancellationToken)
        => PollInternalAsync(cancellationToken);

    private async Task<IReadOnlyList<DeviceReading>> PollInternalAsync(CancellationToken ct)
    {
        var results = new List<DeviceReading>();
        var hidDevices = await Task.Run(() => HidNative.GetCachedHidDevices(), ct);

        // Group HID collections by physical USB ContainerId (or VID:PID:Serial)
        var groups = hidDevices
            .Where(d => d.VendorId != 0 && d.ProductId != 0 &&
                        !d.DevicePath.Contains("00001124-", StringComparison.OrdinalIgnoreCase) &&
                        !d.DevicePath.Contains("bthle", StringComparison.OrdinalIgnoreCase) &&
                        d.VendorId != LogitechHidppParser.LogitechVendorId &&
                        !PlayStationReportParser.IsDualShock4(d.VendorId, d.ProductId) &&
                        !PlayStationReportParser.IsDualSense(d.VendorId, d.ProductId) &&
                        !SwitchReportParser.IsSwitchController(d.VendorId, d.ProductId))
            .GroupBy(d => d.ContainerId?.ToString("N") ?? $"{d.VendorId:x4}:{d.ProductId:x4}:{d.SerialNumber}")
            .ToList();

        // Check if a Semico cable sibling (1A2C:A036 AJAZZ AK820 Max Plus or 1A2C:A034 Attack Shark X98) is also connected,
        // so the generic 1A2C:8FFF dongle ("2.4 Wireless Device") gets the exact model name and avoids duplicate silent cards.
        ushort knownSemicoCablePid = groups
            .Select(g => g.First())
            .Where(d => d.VendorId == RadioDongleParsers.SemicoVid && d.ProductId is 0xA036 or 0xA034)
            .Select(d => d.ProductId)
            .FirstOrDefault();

        // Poll Semico 1A2C:8FFF dongle before its cable sibling so 2.4G mode answers immediately while charging on USB-C
        groups = groups
            .OrderByDescending(g =>
            {
                var d = g.First();
                return d.VendorId == RadioDongleParsers.SemicoVid && d.ProductId == 0x8FFF;
            })
            .ToList();

        bool semicoOnlineFound = false;

        foreach (var grp in groups)
        {
            if (ct.IsCancellationRequested) break;

            var list = grp.ToList();
            var primary = list[0];
            string? bestProduct = list.Select(x => x.ProductName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            string? bestMfg = list.Select(x => x.ManufacturerName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));

            var descriptors = list.Select(d => new RadioDongleParsers.HidInterfaceDescriptor(
                d.UsagePage,
                d.Usage,
                d.InputReportLength,
                d.OutputReportLength,
                d.FeatureReportLength,
                RadioDongleParsers.ParseUsbInterfaceNumber(d.DevicePath) ?? RadioDongleParsers.ParseUsbInterfaceNumber(d.InstanceId)))
                .ToList();

            if (!RadioDongleParsers.IsRadio24GhzPeripheral(primary.VendorId, primary.ProductId, bestProduct, bestMfg, descriptors))
                continue;

            // Skip inactive Semico sibling PID if the active Semico dongle/cable already answered online
            if (semicoOnlineFound && RadioDongleParsers.IsSemicoKeyboardPid(primary.VendorId, primary.ProductId))
                continue;

            string fallbackId = primary.ContainerId.HasValue
                ? $"radio24:{primary.VendorId:x4}:{primary.ProductId:x4}:{primary.ContainerId.Value:N}"
                : $"radio24:{primary.VendorId:x4}:{primary.ProductId:x4}:{primary.SerialNumber ?? "0"}";

            // Special dual-slot handler: Rongyuan (RY) 2.4G receivers can report BOTH a paired keyboard AND a paired mouse!
            bool isRongyuan = (RadioDongleParsers.IsKnownRongyuanReceiverPid(primary.VendorId, primary.ProductId) ||
                               primary.VendorId == RadioDongleParsers.RongyuanAjazzVid) &&
                              RadioDongleParsers.HasRongyuanControlCollection(descriptors);

            if (isRongyuan)
            {
                await PollRongyuanReceiverGroupAsync(primary, list, bestProduct, bestMfg, fallbackId, results, ct);
                continue;
            }

            DeviceType devType = ClassifyGroup(list, primary.VendorId, primary.ProductId, bestProduct);
            string displayName = BuildFriendlyName(primary.VendorId, primary.ProductId, bestProduct, bestMfg, devType, knownSemicoCablePid);

            ParsedBattery battery = default;
            string providerLabel = UiText.Get("Радиоканал 2.4 ГГц");

            // Rate-limit active RF feature/output queries to 25s per dongle (prevents 1K-8K gaming mouse micro-stutter
            // and stops sleeping docks/keyboards from being woken every few seconds!)
            long nowMs = Environment.TickCount64;
            bool recentlyProbed = _lastProbeAttemptMs.TryGetValue(fallbackId, out long lastProbe) &&
                                  (nowMs - lastProbe) < 25_000;

            if (recentlyProbed)
            {
                if (_idleCache.TryGetValue(fallbackId, out var freshCached) &&
                    freshCached.LastSeenUtc > DateTimeOffset.UtcNow.AddMinutes(-10))
                {
                    battery = freshCached.Battery;
                    providerLabel = freshCached.ProviderLabel;
                }
            }
            else
            {
                _lastProbeAttemptMs[fallbackId] = nowMs;
                bool skipGenericOem = false;

                // === Step 1: Brand-specific verified read-only HID protocols ===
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
                else if (primary.VendorId == RadioDongleParsers.EightBitDoVid)
                {
                    battery = await TryRead8BitDoBatteryAsync(list, ct);
                    if (battery.IsValid) providerLabel = "8BitDo 2.4 GHz HID";
                }
                else if (primary.VendorId == RadioDongleParsers.AsusVid)
                {
                    battery = await TryReadAsusRogBatteryAsync(list, ct);
                    if (battery.IsValid) providerLabel = "ASUS ROG 2.4 GHz HID";
                }
                else if (primary.VendorId == RadioDongleParsers.KeychronVid)
                {
                    battery = await TryReadKeychronBatteryAsync(list, ct);
                    if (battery.IsValid) providerLabel = "Keychron 2.4 GHz HID";
                }
                else if (primary.VendorId == RadioDongleParsers.AppleSharedDongleVid && primary.ProductId == 0x024F)
                {
                    if (RadioDongleParsers.HasBy05AcWirelessLayout(descriptors))
                    {
                        battery = await TryReadCompxKeyboardProtocolAsync(list, ct);
                        if (battery.IsValid) providerLabel = "BY 2.4 GHz Keyboard HID";
                    }
                    else if (RadioDongleParsers.HasSonix05AcWirelessLayout(descriptors))
                    {
                        var (sonixBatt, _) = await TryReadSonixKeyboardBatteryAsync(primary.VendorId, primary.ProductId, list, ct);
                        battery = sonixBatt;
                        if (battery.IsValid) providerLabel = "SONiX 2.4 GHz Keyboard HID";
                    }
                    skipGenericOem = true;
                }
                else if (RadioDongleParsers.IsKnownSonixKeyboardPid(primary.VendorId, primary.ProductId))
                {
                    if (primary.VendorId == RadioDongleParsers.SonixVid && primary.ProductId == 0xFEFC)
                    {
                        battery = await TryReadSonixFefcBatteryAsync(list, ct);
                        if (battery.IsValid) providerLabel = "SONiX 2.4 GHz Keyboard HID";
                    }
                    else
                    {
                        var (sonixBatt, reportedZeroOnly) = await TryReadSonixKeyboardBatteryAsync(primary.VendorId, primary.ProductId, list, ct);
                        battery = sonixBatt;
                        if (battery.IsValid)
                        {
                            providerLabel = "SONiX 2.4 GHz Keyboard HID";
                        }
                        else if (reportedZeroOnly && primary.VendorId == RadioDongleParsers.SonixVid && primary.ProductId == 0xFDFD)
                        {
                            providerLabel = UiText.Get("2.4 ГГц: приёмник не сообщил заряд. Разбудите клавиатуру или попробуйте Bluetooth.");
                        }
                    }
                    skipGenericOem = true;
                }
                else if (RadioDongleParsers.IsSemicoKeyboardPid(primary.VendorId, primary.ProductId))
                {
                    battery = await TryReadSemicoKeyboardBatteryAsync(list, ct);
                    if (battery.IsValid)
                    {
                        providerLabel = "Semico 2.4 GHz Keyboard HID";
                        semicoOnlineFound = true;
                    }
                    skipGenericOem = true;
                }
                else if (RadioDongleParsers.IsEvisionKeyboardPid(primary.VendorId, primary.ProductId) ||
                         RadioDongleParsers.IsEvisionMousePid(primary.VendorId, primary.ProductId) ||
                         (primary.VendorId == RadioDongleParsers.EvisionVid && primary.ProductId == 0x5055 &&
                          RadioDongleParsers.IsKnownEvisionCableProduct(bestProduct)))
                {
                    battery = await TryReadEvisionBatteryAsync(primary.VendorId, primary.ProductId, bestProduct, list, ct);
                    if (battery.IsValid) providerLabel = "EVision 2.4 GHz HID";
                    skipGenericOem = true;
                }
                else if (RadioDongleParsers.IsIchipKeyboardPid(primary.VendorId, primary.ProductId))
                {
                    battery = await TryReadIchipKeyboardBatteryAsync(list, ct);
                    if (battery.IsValid) providerLabel = "I-CHIP 2.4 GHz Keyboard HID";
                    skipGenericOem = true;
                }
                else if (primary.VendorId == RadioDongleParsers.CompxVid1 && primary.ProductId == 0x2420)
                {
                    battery = await Task.Run(() => TryReadAkko2420KeyboardBattery(list), ct);
                    if (battery.IsValid) providerLabel = "2.4 GHz Keyboard HID";
                }
                else if (RadioDongleParsers.IsAjazzMousePid(primary.VendorId, primary.ProductId))
                {
                    if (primary.VendorId == RadioDongleParsers.AjazzAj200pVid)
                    {
                        battery = await TryReadAjazzAj200pBatteryAsync(list, ct);
                        if (battery.IsValid) providerLabel = "AJAZZ AJ200 2.4 GHz HID";
                    }
                    else
                    {
                        battery = await TryReadAjazzAj179BatteryAsync(list, ct);
                        if (battery.IsValid) providerLabel = "AJAZZ 2.4 GHz Mouse HID";
                    }
                    skipGenericOem = true;
                }
                else if (primary.VendorId is RadioDongleParsers.LamzuAuroraVid1 or RadioDongleParsers.LamzuAuroraVid2)
                {
                    var (auroraBatt, auroraLabel, _) = await TryReadAuroraPage83BatteryAsync(primary.ProductId, list, ct);
                    if (auroraBatt.IsValid)
                    {
                        battery = auroraBatt;
                        providerLabel = auroraLabel;
                    }
                    skipGenericOem = true;
                }
                else if (RadioDongleParsers.IsArdorEdgeHeadset(primary.VendorId, primary.ProductId, bestProduct))
                {
                    // ARDOR GAMING Edge Wireless (3206:0861/0871/0881) exposes only Audio + Consumer Control (000C:0001)
                    // over 2.4 GHz USB without a vendor HID battery endpoint; battery % is natively available via Bluetooth.
                    if (!list.Any(x => x.UsagePage >= 0xFF00))
                    {
                        providerLabel = UiText.Get("2.4 ГГц (датчик % только по Bluetooth)");
                        skipGenericOem = true;
                    }
                }
                else if (primary.VendorId is RadioDongleParsers.MchoseRealtekVid or RadioDongleParsers.MchoseG3Vid
                                          or RadioDongleParsers.MchoseV9ProVid or RadioDongleParsers.MchoseG7Vid ||
                         (bestProduct?.Contains("mchose", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    var (mcBatt, mcLabel) = await TryReadMchoseUnifiedBatteryAsync(primary.VendorId, primary.ProductId, devType, bestProduct, list, ct);
                    if (mcBatt.IsValid)
                    {
                        battery = mcBatt;
                        providerLabel = mcLabel;
                    }

                    if (devType == DeviceType.Headphones || RadioDongleParsers.IsMchoseHeadset(primary.VendorId, primary.ProductId, bestProduct))
                        skipGenericOem = true;
                }

                // === Step 2: Universal Cross-Brand Read-Only OEM Probe Chain ===
                // Covers Ajazz (any chipset), Lamzu, AULA, MCHOSE CompX/G-series, VXE, VGN, ATK, Darmoshark,
                // Attack Shark, Redragon, Royal Kludge, Epomaker, Akko, Pulsar, Ardor, Keychron QMK/VIA, and OEM dongles.
                if (!battery.IsValid && !skipGenericOem)
                {
                    var (oemBatt, oemLabel) = await TryReadUniversalOemBatteryAsync(list, devType, ct);
                    if (oemBatt.IsValid)
                    {
                        battery = oemBatt;
                        providerLabel = oemLabel;
                    }
                }

                // Preserve last valid battery reading across brief RF idle sleep (up to 10 min while dongle stays plugged in)
                if (battery.IsValid)
                {
                    _idleCache[fallbackId] = new CachedRadioReading(battery, providerLabel, DateTimeOffset.UtcNow);
                }
                else if (_idleCache.TryGetValue(fallbackId, out var cached) &&
                         cached.Battery.IsValid && cached.LastSeenUtc > DateTimeOffset.UtcNow.AddMinutes(-10))
                {
                    battery = cached.Battery;
                    providerLabel = cached.ProviderLabel;
                }
                else if (primary.VendorId == RadioDongleParsers.SonixVid && primary.ProductId == 0xFDFD)
                {
                    // Preserve the probe result and its diagnostic during the polling cooldown.
                    _idleCache[fallbackId] = new CachedRadioReading(battery, providerLabel, DateTimeOffset.UtcNow);
                }
            }

            if (RadioDongleParsers.IsSemicoKeyboardPid(primary.VendorId, primary.ProductId) && battery.IsValid)
                semicoOnlineFound = true;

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

    // === RAZER ===

    private static ParsedBattery TryReadRazerBattery(List<HidNative.HidDeviceInfo> interfaces)
    {
        var ctrl = interfaces.FirstOrDefault(x => x.FeatureReportLength == 91)
                   ?? interfaces.FirstOrDefault(x => x.UsagePage >= 0xFF00 && x.FeatureReportLength >= 90);
        if (ctrl is null)
            return default;

        try
        {
            using var handle = HidNative.CreateFile(
                ctrl.DevicePath, 0,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);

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

    // === STEELSERIES ===

    private static async Task<ParsedBattery> TryReadSteelSeriesBatteryAsync(List<HidNative.HidDeviceInfo> interfaces, CancellationToken ct)
    {
        var vendorIfaces = interfaces
            .Where(x => x.UsagePage >= 0xFF00 && x.OutputReportLength >= 32 && x.InputReportLength >= 16)
            .Take(2);

        foreach (var iface in vendorIfaces)
        {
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

    // === CORSAIR ===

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

    // === HYPERX ===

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

    // === 8BITDO (Ultimate 2.4G / Ultimate 2 / 2C / Pro 2 + Charging Dock) ===

    private static async Task<ParsedBattery> TryRead8BitDoBatteryAsync(List<HidNative.HidDeviceInfo> interfaces, CancellationToken ct)
    {
        // 1. Vendor config channel (UsagePage 0xFF7A / 0xFFA0 / >= 0xFF00, or any bidirectional >= 19-byte endpoint)
        var vendorIfaces = interfaces
            .Where(x => x.OutputReportLength >= 8 && x.InputReportLength >= 19)
            .OrderByDescending(x => x.UsagePage is 0xFF7A or 0xFFA0)
            .ThenByDescending(x => x.UsagePage >= 0xFF00)
            .Take(3);

        foreach (var iface in vendorIfaces)
        {
            if (ct.IsCancellationRequested) break;

            foreach (bool shortMode in new[] { false, true })
            {
                var req = RadioDongleParsers.Build8BitDoStatusRequest(iface.OutputReportLength, shortMode);
                var resp = await SendReadOnlyVendorQueryAsync(
                    iface, req, ct,
                    responseMatcher: r => r.Length >= 19 && r[0] == 0x02 && r[1] is 0x04 or 0x05 or 0x22);

                if (resp is not null)
                {
                    var parsed = RadioDongleParsers.Parse8BitDoConfigResponse(resp);
                    if (parsed.IsValid)
                        return parsed;
                }
            }
        }

        // 2. SDL_hidapi_8bitdo wireless state input reports:
        //    - Enhanced Report ID 0x04 / 0x01 / 0x03 (>= 15 bytes, byte[14]: bit 7 = charging, bits 0..6 = %)
        //    - Legacy Report ID 0x01 (>= 12 bytes, byte[11] = %)
        var gamepadIfaces = interfaces
            .Where(x => x.UsagePage == 0x01 && x.Usage is 0x04 or 0x05 && x.InputReportLength >= 12)
            .OrderByDescending(x => x.InputReportLength >= 34)
            .Take(2);

        foreach (var iface in gamepadIfaces)
        {
            if (ct.IsCancellationRequested) break;

            var parsed = await TryRead8BitDoInputReportAsync(iface, ct);
            if (parsed.IsValid)
                return parsed;
        }

        return default;
    }

    private static async Task<ParsedBattery> TryRead8BitDoInputReportAsync(HidNative.HidDeviceInfo iface, CancellationToken ct)
    {
        try
        {
            // Try non-blocking HidD_GetInputReport for BOTH Enhanced 0x04 and Standard 0x01 first
            using (var h = HidNative.CreateFile(iface.DevicePath, 0, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (!h.IsInvalid)
                {
                    // On Ultimate 2/3 & Pro 2/3, reading Feature Report 0x06 or 0x30 wakes SDL enhanced telemetry (read-only!)
                    if (iface.FeatureReportLength >= 14)
                    {
                        foreach (byte featId in new byte[] { 0x06, 0x30 })
                        {
                            var featBuf = new byte[iface.FeatureReportLength];
                            featBuf[0] = featId;
                            HidNative.HidD_GetFeature(h, featBuf, (uint)featBuf.Length);
                        }
                    }

                    foreach (byte repId in new byte[] { 0x04, 0x01, 0x03 })
                    {
                        var buf = new byte[iface.InputReportLength];
                        buf[0] = repId;
                        if (HidNative.HidD_GetInputReport(h, buf, (uint)buf.Length))
                        {
                            var parsed = RadioDongleParsers.Parse8BitDoInputReport(buf);
                            if (parsed.IsValid) return parsed;
                        }
                    }
                }
            }

            // Brief overlapped passive read (140ms) to catch active wireless input report (0x04 / 0x01 / 0x03) without blocking
            using var rh = HidNative.CreateFile(iface.DevicePath, HidNative.GENERIC_READ, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING, HidNative.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (rh.IsInvalid) return default;

            using var rStream = new FileStream(rh, FileAccess.Read, iface.InputReportLength, isAsync: true);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(140);

            var buf2 = new byte[iface.InputReportLength];
            for (int attempt = 0; attempt < 3 && !cts.IsCancellationRequested; attempt++)
            {
                int n = await rStream.ReadAsync(buf2, 0, buf2.Length, cts.Token);
                if (n >= 12)
                {
                    var parsed = RadioDongleParsers.Parse8BitDoInputReport(buf2.AsSpan(0, n));
                    if (parsed.IsValid)
                        return parsed;
                }
            }
        }
        catch
        {
        }

        return default;
    }

    // === ASUS ROG / TUF ===

    private static async Task<ParsedBattery> TryReadAsusRogBatteryAsync(List<HidNative.HidDeviceInfo> interfaces, CancellationToken ct)
    {
        var vendorIfaces = interfaces
            .Where(x => x.UsagePage >= 0xFF00 && (x.OutputReportLength is 64 or 65 || x.FeatureReportLength is 64 or 65))
            .OrderByDescending(x => x.UsagePage == 0xFF01)
            .Take(3);

        foreach (var iface in vendorIfaces)
        {
            if (ct.IsCancellationRequested) break;

            if (iface.OutputReportLength is 64 or 65 && iface.InputReportLength is 64 or 65)
            {
                var req = RadioDongleParsers.BuildAsusRogBatteryRequest(iface.OutputReportLength);
                var resp = await SendReadOnlyVendorQueryAsync(
                    iface, req, ct,
                    responseMatcher: r => RadioDongleParsers.ParseAsusRogBatteryResponse(r).IsValid);

                if (resp is not null)
                {
                    var parsed = RadioDongleParsers.ParseAsusRogBatteryResponse(resp);
                    if (parsed.IsValid) return parsed;
                }
            }
        }

        return default;
    }

    // === KEYCHRON ===

    private static async Task<ParsedBattery> TryReadKeychronBatteryAsync(List<HidNative.HidDeviceInfo> interfaces, CancellationToken ct)
    {
        // 1. Keychron Feature Report 0x52
        foreach (var iface in interfaces.Where(x => x.UsagePage >= 0xFF00 && x.FeatureReportLength >= 6).Take(2))
        {
            try
            {
                using var h = HidNative.CreateFile(iface.DevicePath, 0, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);
                if (h.IsInvalid) continue;

                var resp = new byte[iface.FeatureReportLength];
                resp[0] = 0x52;
                if (HidNative.HidD_GetFeature(h, resp, (uint)resp.Length))
                {
                    var parsed = RadioDongleParsers.ParseKeychronFeature52Response(resp);
                    if (parsed.IsValid) return parsed;
                }
            }
            catch { }
        }

        // 2. QMK / VIA Raw HID (UsagePage 0xFF60, Command 0xA4)
        return await TryReadQmkRawHidBatteryAsync(interfaces, ct);
    }

    // === MCHOSE UNIFIED FAMILY (Headsets V9 Turbo+/V9 Pro/S9/X9, 4D Mice K7/A5/A7, G7, Realtek Mice) ===

    private static Task<(ParsedBattery Battery, string Label)> TryReadMchoseUnifiedBatteryAsync(
        ushort vid,
        ushort pid,
        DeviceType devType,
        string? productName,
        List<HidNative.HidDeviceInfo> interfaces,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            // 1. MCHOSE Wireless Headsets (V9 Turbo+ 3837:600A, V9 Pro 291D:385D, S9 Pro, X9): 0x55 0x65 Interrupt protocol
            if (devType == DeviceType.Headphones || RadioDongleParsers.IsMchoseHeadset(vid, pid, productName))
            {
                var hs = TryReadMchoseHeadsetBattery(interfaces, ct);
                if (hs.IsValid)
                    return (hs, "MCHOSE Headset 2.4 GHz HID");

                // Do NOT fall through to mouse/keyboard probes on a C-Media headset endpoint!
                return (default(ParsedBattery), UiText.Get("Радиоканал 2.4 ГГц"));
            }

            // 2. MCHOSE G7 2.4G Mouse (0xA8A5:0x2255): 65-byte Interrupt 0x55 0x30
            if (vid == RadioDongleParsers.MchoseG7Vid && pid == 0x2255)
            {
                var g7 = TryReadMchoseG7Battery(interfaces, ct);
                if (g7.IsValid)
                    return (g7, "MCHOSE G7 2.4 GHz HID");
            }

            // 3. MCHOSE Next-Gen 4D-Frame Mice (0x3837: K7 Ultra / K7 V2 Ultra+ / A5 V3 / A7 V3): 64-byte Interrupt 0x4D 0x0900
            if (RadioDongleParsers.IsMchose4DMousePid(vid, pid) ||
                (vid == RadioDongleParsers.MchoseG3Vid && devType == DeviceType.Mouse &&
                 interfaces.Any(x => x.UsagePage >= 0xFF00 && x.InputReportLength == 64 && x.OutputReportLength == 64)))
            {
                var m4d = TryReadMchose4DMouseBattery(interfaces, ct);
                if (m4d.IsValid)
                    return (m4d, "MCHOSE 4D 2.4 GHz HID");
            }

            // 4. MCHOSE Realtek Legacy Mice (0x5253 / 0x3837 A5 V2 / A7 / L7 / G3 V2): Inverted Feature Report 0x11
            var realtek = TryReadMchoseRealtekBattery(interfaces);
            if (realtek.IsValid)
                return (realtek, "MCHOSE 2.4 GHz HID");

            return (default(ParsedBattery), UiText.Get("Радиоканал 2.4 ГГц"));
        }, ct);
    }

    private static ParsedBattery TryReadMchoseHeadsetBattery(List<HidNative.HidDeviceInfo> interfaces, CancellationToken ct)
    {
        // 1. Bestechnic M-HUB 0x55 0xAA Audio Protocol (UsagePage 0xFF07 / Usage 0x0222, 64/64 Interrupt)
        //    Used by MCHOSE V9 Pro 2 (3837:6011), R9 (3837:6013), and other Bestechnic MCHOSE headsets.
        var bestechnicCandidates = interfaces
            .Where(x => x.UsagePage == 0xFF07 && x.Usage == 0x0222 && x.InputReportLength >= 64 && x.OutputReportLength >= 64)
            .ToList();

        foreach (var iface in bestechnicCandidates)
        {
            if (ct.IsCancellationRequested) break;

            for (int attempt = 0; attempt < 2 && !ct.IsCancellationRequested; attempt++)
            {
                var req = RadioDongleParsers.BuildMchoseBestechnicBatteryRequest(iface.OutputReportLength);
                bool sawAsleepReply = false;
                var resp = SendSingleHandleInterruptQuery(
                    iface, req, writeTimeoutMs: 400, readWindowMs: 1000, ct,
                    responseMatcher: r =>
                    {
                        var (batt, asleep) = RadioDongleParsers.ParseMchoseBestechnicBatteryResponse(r);
                        if (asleep)
                        {
                            sawAsleepReply = true;
                            return true; // Stop waiting cleanly — dongle confirmed headset is off/asleep
                        }
                        return batt.IsValid;
                    },
                    flushInputQueue: true);

                if (sawAsleepReply)
                    return default;

                if (resp is not null)
                {
                    var (parsed, asleep) = RadioDongleParsers.ParseMchoseBestechnicBatteryResponse(resp);
                    if (asleep) return default;
                    if (parsed.IsValid) return parsed;
                }

                if (attempt == 0 && !ct.IsCancellationRequested)
                    Thread.Sleep(120);
            }

            // Do not send C-Media 55 65 frames to a Bestechnic FF07:0222 endpoint
            return default;
        }

        // 2. C-Media 0x55 0x65 Protocol (UsagePage 0xFF90 / Usage 0x0001, 64/64 Interrupt)
        //    Verified on MCHOSE V9 Turbo+ (3837:600A), V9 Turbo (3837:6009/600D), V9 Pro (291D:385D / 0D8C:0343), S9/X9.
        //    Avoid touching C-Media audio/feature endpoints (0xFF21 / 0xFF22 / 0xFF82) when 0xFF90 exists!
        var candidates = interfaces
            .Where(x => x.UsagePage == 0xFF90 && x.InputReportLength is 64 or 65 && x.OutputReportLength is 64 or 65)
            .ToList();

        if (candidates.Count == 0)
        {
            candidates = interfaces
                .Where(x => x.UsagePage >= 0xFF00 && x.UsagePage is not (0xFF21 or 0xFF22 or 0xFF07) &&
                            x.InputReportLength is 64 or 65 && x.OutputReportLength is 64 or 65)
                .Take(2)
                .ToList();
        }

        foreach (var iface in candidates)
        {
            if (ct.IsCancellationRequested) break;

            // Up to 2 attempts: V9 Turbo+ on weaker USB ports occasionally returns a 0x1A degraded frame once before healthy reply
            for (int attempt = 0; attempt < 2 && !ct.IsCancellationRequested; attempt++)
            {
                var req = RadioDongleParsers.BuildMchoseHeadsetBatteryRequest(iface.OutputReportLength);
                var resp = SendSingleHandleInterruptQuery(
                    iface, req, writeTimeoutMs: 400, readWindowMs: 850, ct,
                    responseMatcher: r => RadioDongleParsers.ParseMchoseHeadsetBatteryResponse(r).IsValid);

                if (resp is not null)
                {
                    var parsed = RadioDongleParsers.ParseMchoseHeadsetBatteryResponse(resp);
                    if (parsed.IsValid)
                        return parsed;
                }

                if (attempt == 0 && !ct.IsCancellationRequested)
                    Thread.Sleep(120);
            }
        }

        return default;
    }

    private static ParsedBattery TryReadMchose4DMouseBattery(List<HidNative.HidDeviceInfo> interfaces, CancellationToken ct)
    {
        var candidates = interfaces
            .Where(x => x.UsagePage >= 0xFF00 && x.InputReportLength == 64 && x.OutputReportLength == 64)
            .OrderByDescending(x => x.UsagePage is 0xFF01 or 0xFF02 or 0xFF00)
            .Take(2);

        foreach (var iface in candidates)
        {
            if (ct.IsCancellationRequested) break;

            for (int attempt = 0; attempt < 2 && !ct.IsCancellationRequested; attempt++)
            {
                var req = RadioDongleParsers.BuildMchose4DMouseBatteryRequest(64);
                var resp = SendSingleHandleInterruptQuery(
                    iface, req, writeTimeoutMs: 300, readWindowMs: 450, ct,
                    responseMatcher: r => RadioDongleParsers.ParseMchose4DMouseBatteryResponse(r).IsValid);

                if (resp is not null)
                {
                    var parsed = RadioDongleParsers.ParseMchose4DMouseBatteryResponse(resp);
                    if (parsed.IsValid)
                        return parsed;
                }

                if (attempt == 0 && !ct.IsCancellationRequested)
                    Thread.Sleep(80);
            }
        }

        return default;
    }

    private static ParsedBattery TryReadMchoseG7Battery(List<HidNative.HidDeviceInfo> interfaces, CancellationToken ct)
    {
        var candidates = interfaces
            .Where(x => x.UsagePage == 0xFF01 && x.InputReportLength == 65 && x.OutputReportLength == 65)
            .Take(2);

        foreach (var iface in candidates)
        {
            if (ct.IsCancellationRequested) break;

            var req = RadioDongleParsers.BuildMchoseG7BatteryRequest(65);
            var resp = SendSingleHandleInterruptQuery(
                iface, req, writeTimeoutMs: 300, readWindowMs: 450, ct,
                responseMatcher: r => RadioDongleParsers.ParseMchoseG7BatteryResponse(r).IsValid);

            if (resp is not null)
            {
                var parsed = RadioDongleParsers.ParseMchoseG7BatteryResponse(resp);
                if (parsed.IsValid)
                    return parsed;
            }
        }

        return default;
    }

    private static byte[]? SendSingleHandleInterruptQuery(
        HidNative.HidDeviceInfo iface,
        byte[] request,
        int writeTimeoutMs,
        int readWindowMs,
        CancellationToken ct,
        Func<byte[], bool> responseMatcher,
        bool flushInputQueue = false)
    {
        try
        {
            using var handle = HidNative.OpenHidOverlapped(iface.DevicePath, writeAccess: true);
            if (handle.IsInvalid)
                return null;

            if (flushInputQueue)
                HidNative.HidD_FlushQueue(handle);

            if (!HidNative.WriteWithTimeout(handle, request, writeTimeoutMs))
                return null;

            var resp = new byte[Math.Max((int)iface.InputReportLength, 64)];
            var sw = System.Diagnostics.Stopwatch.StartNew();

            while (!ct.IsCancellationRequested && sw.ElapsedMilliseconds < readWindowMs)
            {
                int remain = Math.Max(40, readWindowMs - (int)sw.ElapsedMilliseconds);
                int n = HidNative.ReadWithTimeout(handle, resp, remain);
                if (n <= 0)
                    break;

                var packet = resp[..n];
                if (responseMatcher(packet))
                    return packet;
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"HID interrupt query warning ({iface.VendorId:X4}:{iface.ProductId:X4}): {ex.Message}");
        }

        return null;
    }

    // === MCHOSE REALTEK (VID 0x5253 / 0x3837 — Inverted Feature Report 0x11) ===

    private static ParsedBattery TryReadMchoseRealtekBattery(List<HidNative.HidDeviceInfo> interfaces)
    {
        var vendorIfaces = interfaces
            .Where(x => x.UsagePage >= 0xFF00 && x.FeatureReportLength >= 20)
            .OrderByDescending(x => x.UsagePage == 0xFF01)
            .ThenByDescending(x => x.FeatureReportLength == 65)
            .Take(3);

        foreach (var iface in vendorIfaces)
        {
            try
            {
                using var h = HidNative.CreateFile(iface.DevicePath, 0, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);
                if (h.IsInvalid) continue;

                int len = iface.FeatureReportLength;
                var req = RadioDongleParsers.BuildMchoseRealtekBatteryRequest(len);
                if (!HidNative.HidD_SetFeature(h, req, (uint)req.Length))
                    continue;

                Thread.Sleep(45);

                var resp = new byte[len];
                resp[0] = 0x11;
                if (!HidNative.HidD_GetFeature(h, resp, (uint)resp.Length))
                    continue;

                var parsed = RadioDongleParsers.ParseMchoseRealtekBatteryResponse(resp);
                if (parsed.IsValid)
                    return parsed;
            }
            catch (Exception ex)
            {
                LogService.Warn($"MCHOSE 2.4G battery query warning: {ex.Message}");
            }
        }

        return default;
    }

    // === UNIVERSAL CROSS-BRAND READ-ONLY OEM PROBE CHAIN ===
    // Safely probes verified read-only battery queries on matching vendor report sizes across ANY 2.4 GHz dongle:
    // Ajazz (SONiX / Semico / EVision / Rongyuan / CompX / VIA), AULA, MCHOSE, Lamzu Aurora, CompX Mice, QMK/VIA, I-CHIP.

    private async Task<(ParsedBattery Battery, string ProtocolLabel)> TryReadUniversalOemBatteryAsync(
        List<HidNative.HidDeviceInfo> interfaces,
        DeviceType devType,
        CancellationToken ct)
    {
        var vendorIfaces = interfaces
            .Where(x => x.UsagePage >= 0xFF00)
            .OrderByDescending(x => x.UsagePage is 0xFF00 or 0xFF02 or 0xFF05 or 0xFFFF or 0xFF60 or 0xFF1C or 0xFF80)
            .ToList();

        // For wireless headsets exposing 0xFF90 64-byte interrupt endpoint (MCHOSE / C-Media ODM), try 0x55 0x65 FIRST!
        if (devType == DeviceType.Headphones)
        {
            var hs = TryReadMchoseHeadsetBattery(vendorIfaces, ct);
            if (hs.IsValid)
                return (hs, "2.4 GHz Headset HID");

            // Never send mouse/keyboard probes (Aurora/CompX) to a C-Media audio headset dongle!
            return (default, UiText.Get("Радиоканал 2.4 ГГц"));
        }

        // For keyboards, try exact descriptor-matched keyboard protocols FIRST!
        if (devType == DeviceType.Keyboard)
        {
            // 1. Semico AA 55 CC 33 0E (FF02:0002, 65/65 — AJAZZ AK820 Max Plus, Attack Shark X98)
            if (vendorIfaces.Any(x => x.UsagePage == 0xFF02 && x.Usage == 0x0002 && x.InputReportLength == 65 && x.OutputReportLength == 65))
            {
                var sem = await TryReadSemicoKeyboardBatteryAsync(vendorIfaces, ct);
                if (sem.IsValid)
                    return (sem, "Semico 2.4 GHz Keyboard HID");
            }

            // 2. EVision / Telink 0x04 / 0x1A (FF1C:0092, >=32/>=32 — AJAZZ AK992 / AK966 / VGN / ATK)
            if (vendorIfaces.Any(x => x.UsagePage == 0xFF1C && x.Usage == 0x0092 && x.InputReportLength >= 32 && x.OutputReportLength >= 32))
            {
                var ev = await TryReadEvisionBatteryAsync(vendorIfaces[0].VendorId, vendorIfaces[0].ProductId, vendorIfaces[0].ProductName, vendorIfaces, ct);
                if (ev.IsValid)
                    return (ev, "EVision 2.4 GHz Keyboard HID");
            }

            // 3. SONiX FEFC (FF80:0001, 33/33 — AJAZZ AK820 MAX, AULA F87 Pro V2C)
            if (vendorIfaces.Any(x => x.UsagePage == 0xFF80 && x.Usage == 0x0001 && x.InputReportLength == 33 && x.OutputReportLength == 33))
            {
                var fefc = await TryReadSonixFefcBatteryAsync(vendorIfaces, ct);
                if (fefc.IsValid)
                    return (fefc, "SONiX 2.4 GHz Keyboard HID");
            }

            // 4. SONiX 20 01 / GET_DEVICE_INFO AA 10 18/30/38 / VIA 08 00 07 (FF60/FF68/FF59:0061, 33 or 65 — AJAZZ AK820 Pro/MAX/Max Plus, AK980 V2)
            if (vendorIfaces.Any(x => (x.UsagePage is 0xFF60 or 0xFF68 or 0xFF59 && x.Usage == 0x0061 && x.InputReportLength is 33 or 65 && x.OutputReportLength is 33 or 65) ||
                                      (x.UsagePage == 0xFF13 && x.FeatureReportLength >= 64)))
            {
                var (sonix, _) = await TryReadSonixKeyboardBatteryAsync(vendorIfaces[0].VendorId, vendorIfaces[0].ProductId, vendorIfaces, ct);
                if (sonix.IsValid)
                    return (sonix, "SONiX 2.4 GHz Keyboard HID");
            }

            // 5. Rongyuan FFFF:0002 (FeatureReport >= 7 — AJAZZ / Akko / MonsGeek)
            if (vendorIfaces.Any(x => x.UsagePage == 0xFFFF && x.Usage == 0x0002 && x.FeatureReportLength >= 7))
            {
                var ry = await Task.Run(() => TryReadRongyuanStatus(vendorIfaces), ct);
                if (ry.IsValid && ry.KeyboardBattery.IsValid)
                    return (ry.KeyboardBattery, "Rongyuan 2.4 GHz Keyboard HID");
            }

            // 6. CompX / BY 20-byte keyboard protocol (Report 0x13 / 0x4A — AULA, MCHOSE, Ajazz BY, Royal Kludge)
            var kb = await TryReadCompxKeyboardProtocolAsync(vendorIfaces, ct);
            if (kb.IsValid)
                return (kb, "2.4 GHz Keyboard HID");

            // 7. QMK Raw HID (FF60, 0xA4)
            var qmkKb = await TryReadQmkRawHidBatteryAsync(vendorIfaces, ct);
            if (qmkKb.IsValid)
                return (qmkKb, "QMK 2.4 GHz Keyboard HID");
        }

        // 1. Lamzu Aurora / Attack Shark 64/65-byte Feature Report protocol (Command 0x83)
        foreach (var iface in vendorIfaces.Where(x => x.FeatureReportLength is >= 64 and <= 128).Take(4))
        {
            if (ct.IsCancellationRequested) break;

            var parsed = TryReadLamzuAuroraFeature(iface, 0, out _);
            if (parsed.IsValid)
                return (parsed, "Lamzu Aurora 2.4 GHz HID");
        }

        // 2. CompX CX52850 17-byte protocol (Report ID 0x08 / Command 0x04)
        var compxReq = RadioDongleParsers.BuildCompxBatteryRequest();
        foreach (var iface in vendorIfaces.Where(x => x.OutputReportLength == 17 && x.InputReportLength == 17).Take(3))
        {
            if (ct.IsCancellationRequested) break;

            var resp = await SendReadOnlyVendorQueryAsync(
                iface, compxReq, ct,
                responseMatcher: r => r.Length >= 10 && r[0] == 0x08 && r[1] == 0x04);

            if (resp is not null)
            {
                var parsed = RadioDongleParsers.ParseCompxBatteryResponse(resp);
                if (parsed.IsValid)
                    return (parsed, "CompX 2.4 GHz HID");
            }
        }

        foreach (var iface in vendorIfaces.Where(x => x.FeatureReportLength == 17).Take(2))
        {
            if (ct.IsCancellationRequested) break;

            var parsed = TryReadCompxFeature(iface, compxReq);
            if (parsed.IsValid)
                return (parsed, "CompX 2.4 GHz HID");
        }

        // 3. CompX / AULA / MCHOSE 20-byte Keyboard protocol (if device wasn't already tried above as Keyboard)
        if (devType != DeviceType.Keyboard)
        {
            var kb = await TryReadCompxKeyboardProtocolAsync(vendorIfaces, ct);
            if (kb.IsValid)
                return (kb, "CompX 2.4 GHz HID");
        }

        // 4. QMK / VIA Raw HID (UsagePage 0xFF60, Command 0xA4)
        var qmk = await TryReadQmkRawHidBatteryAsync(vendorIfaces, ct);
        if (qmk.IsValid)
            return (qmk, "QMK 2.4 GHz HID");

        // 5. Lamzu Aurora 64/65-byte Interrupt Output/Input fallback
        foreach (var iface in vendorIfaces.Where(x => x.OutputReportLength is 64 or 65 && x.InputReportLength is 64 or 65).Take(2))
        {
            if (ct.IsCancellationRequested) break;

            foreach (bool unprefixed in new[] { false, true })
            {
                var req = RadioDongleParsers.BuildLamzuAuroraBatteryRequest(iface.OutputReportLength, unprefixed);
                var resp = await SendReadOnlyVendorQueryAsync(
                    iface, req, ct,
                    responseMatcher: r => RadioDongleParsers.ParseLamzuAuroraBatteryResponse(r).IsValid);

                if (resp is not null)
                {
                    var parsed = RadioDongleParsers.ParseLamzuAuroraBatteryResponse(resp);
                    if (parsed.IsValid)
                        return (parsed, "Lamzu Aurora 2.4 GHz HID");
                }
            }
        }

        return (default, UiText.Get("Радиоканал 2.4 ГГц"));
    }

    private static async Task<ParsedBattery> TryReadCompxKeyboardProtocolAsync(List<HidNative.HidDeviceInfo> vendorIfaces, CancellationToken ct)
    {
        // Request variants:
        // (1) AULA F75/F87/F99 (3554:FA09): [0x13, 0x4A, 0x00, ..., checksum 0x5D]
        // (2) MCHOSE G87/G75/K99 (41E4:2001): [0x13, 0x4A, 0x01, ..., checksum 0x5E]
        // (3) Sub-param 0x01 without trailing checksum
        byte[][] variants =
        [
            RadioDongleParsers.BuildCompxKeyboardBatteryRequest(subParam: 0x00, includeChecksum: true),
            RadioDongleParsers.BuildCompxKeyboardBatteryRequest(subParam: 0x01, includeChecksum: true),
            RadioDongleParsers.BuildCompxKeyboardBatteryRequest(subParam: 0x01, includeChecksum: false),
        ];

        // Interrupt Output/Input (length 20 or >= 20) — single overlapped handle with flushed queue
        var intIfaces = vendorIfaces
            .Where(x => x.OutputReportLength >= 20 && x.InputReportLength >= 20 && x.OutputReportLength <= 65)
            .OrderByDescending(x => x.OutputReportLength == 20)
            .ThenByDescending(x => x.UsagePage == 0xFF02)
            .Take(3);

        foreach (var iface in intIfaces)
        {
            if (ct.IsCancellationRequested) break;

            foreach (var reqBase in variants)
            {
                var req = new byte[iface.OutputReportLength];
                Array.Copy(reqBase, req, Math.Min(reqBase.Length, req.Length));

                var resp = await Task.Run(() => SendSingleHandleInterruptQuery(
                    iface, req, writeTimeoutMs: 350, readWindowMs: 750, ct,
                    responseMatcher: r => RadioDongleParsers.ParseCompxKeyboardBatteryResponse(r).IsValid,
                    flushInputQueue: true), ct);

                if (resp is not null)
                {
                    var parsed = RadioDongleParsers.ParseCompxKeyboardBatteryResponse(resp);
                    if (parsed.IsValid)
                        return parsed;
                }
            }
        }

        // Feature Report fallback (length 20..65)
        var featIfaces = vendorIfaces
            .Where(x => x.FeatureReportLength >= 20 && x.FeatureReportLength <= 65)
            .OrderByDescending(x => x.FeatureReportLength == 20)
            .ThenByDescending(x => x.UsagePage == 0xFF02)
            .Take(2);

        foreach (var iface in featIfaces)
        {
            if (ct.IsCancellationRequested) break;

            try
            {
                using var h = HidNative.CreateFile(iface.DevicePath, 0, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);
                if (h.IsInvalid) continue;

                foreach (var reqBase in variants)
                {
                    var req = new byte[iface.FeatureReportLength];
                    Array.Copy(reqBase, req, Math.Min(reqBase.Length, req.Length));

                    if (!HidNative.HidD_SetFeature(h, req, (uint)req.Length))
                        continue;

                    Thread.Sleep(40);

                    var resp = new byte[iface.FeatureReportLength];
                    resp[0] = 0x13;
                    if (!HidNative.HidD_GetFeature(h, resp, (uint)resp.Length))
                        continue;

                    var parsed = RadioDongleParsers.ParseCompxKeyboardBatteryResponse(resp);
                    if (parsed.IsValid)
                        return parsed;
                }
            }
            catch { }
        }

        return default;
    }

    // === SONiX / SEMICO / EVISION / RONGYUAN / I-CHIP / AJAZZ KEYBOARD & MOUSE READERS ===

    private Task<(ParsedBattery Battery, bool FirmwareReportedZeroOnly)> TryReadSonixKeyboardBatteryAsync(
        ushort vid,
        ushort pid,
        List<HidNative.HidDeviceInfo> interfaces,
        CancellationToken ct)
    {
        return Task.Run<(ParsedBattery, bool)>(() =>
        {
            // 0. Legacy AK820 Pro USB Feature Report channel (0xFF13, 65B): [00 20 01 ...] -> [00 20 01 00 <pct|FF>]
            var legacyFeatureIface = interfaces.FirstOrDefault(x => x.UsagePage == 0xFF13 && x.FeatureReportLength >= 64);
            if (legacyFeatureIface is not null)
            {
                var featBatt = TryReadSonixLegacyFeatureBattery(legacyFeatureIface);
                if (featBatt.IsValid)
                    return (featBatt, false);
            }

            bool allow65 = vid == RadioDongleParsers.SonixVid;
            bool ak820ProReceiver = vid == RadioDongleParsers.SonixVid && pid == 0xFDFD;
            bool preferIface3 = (vid == RadioDongleParsers.AppleSharedDongleVid && pid == 0x024F) ||
                                (vid == RadioDongleParsers.SonixVid && pid is 0xFDFD or 0xFEFE or 0xFEFD or 0xFEF9 or 0xFEFA);

            var candidates = interfaces
                .Where(x => (x.UsagePage == 0xFF60 || (vid == RadioDongleParsers.SonixVid && x.UsagePage is 0xFF68 or 0xFF59)) &&
                            x.Usage == 0x0061 &&
                            x.InputReportLength == x.OutputReportLength &&
                            (x.OutputReportLength == 33 || (allow65 && x.OutputReportLength == 65)))
                .OrderByDescending(x =>
                {
                    int? ifaceNum = RadioDongleParsers.ParseUsbInterfaceNumber(x.DevicePath) ??
                                    RadioDongleParsers.ParseUsbInterfaceNumber(x.InstanceId);
                    int score = 0;
                    if (x.UsagePage == 0xFF60) score += 40;
                    else if (x.UsagePage == 0xFF68) score += 35;
                    else if (x.UsagePage == 0xFF59) score += 20;

                    if (preferIface3 && ifaceNum == 3) score += 30;
                    else if (ifaceNum == 2 && x.UsagePage == 0xFF68) score += 30;
                    else if (ifaceNum == 4) score += 10;

                    // Prefer 33B MI_03 first on FDFD/FEFE/05AC, 65B first on FEFA/FEF9/8039
                    bool prefer65 = vid == RadioDongleParsers.SonixVid && pid is 0xFEF9 or 0xFEFA or 0x8039;
                    if (prefer65 && x.OutputReportLength == 65) score += 15;
                    else if (!prefer65 && x.OutputReportLength == 33) score += 15;

                    return score;
                })
                .Take(3)
                .ToList();

            // Some SONiX 0C45 dongles only reply on MI_03/MI_04 while companion vendor collections are also open
            // (never open standard keyboard/mouse collections 0001:0006 or 0001:0002!).
            var companionHandles = new List<Microsoft.Win32.SafeHandles.SafeFileHandle>();
            bool sawZero2001 = false;
            var diagNotes = new List<string>();

            try
            {
                if (vid == RadioDongleParsers.SonixVid)
                {
                    foreach (var v in interfaces.Where(x => x.UsagePage >= 0xFF00))
                    {
                        if (candidates.Any(c => string.Equals(c.DevicePath, v.DevicePath, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        var ch = HidNative.CreateFile(v.DevicePath, 0, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                            IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);
                        if (!ch.IsInvalid)
                            companionHandles.Add(ch);
                        else
                            ch.Dispose();
                    }
                }

                foreach (var iface in candidates)
                {
                    if (ct.IsCancellationRequested) break;

                    try
                    {
                        using var handle = HidNative.OpenHidOverlapped(iface.DevicePath, writeAccess: true);
                        if (handle.IsInvalid) continue;

                        int reportLen = iface.OutputReportLength;
                        int? ifaceNum = RadioDongleParsers.ParseUsbInterfaceNumber(iface.DevicePath) ??
                                        RadioDongleParsers.ParseUsbInterfaceNumber(iface.InstanceId);

                        // Official AK820 Pro / SONiX driver waits 35ms after open before first command
                        Thread.Sleep(35);

                        if (reportLen == 33)
                        {
                            // --- 33-BYTE SONiX CHANNEL (e.g. AK820 Pro 0C45:FDFD MI_03, AK820 MAX 05AC:024F, AK980 V2 0C45:FEFE) ---

                            // 1. Standard SONiX 20 01 battery query (retry once to wake 2.4G link)
                            var req20 = RadioDongleParsers.BuildSonixBatteryRequest(33);
                            bool gotZeroHere = false;

                            for (int attempt = 0; attempt < 2 && !ct.IsCancellationRequested; attempt++)
                            {
                                HidNative.HidD_FlushQueue(handle);
                                if (!WriteHidOutputWithFallback(handle, req20, 350))
                                    break;

                                var r = ReadMatchingPacket(handle, iface.InputReportLength, 550, ct, pkt =>
                                {
                                    var (b, zero) = RadioDongleParsers.ParseSonixBatteryResponse(pkt);
                                    return b.IsValid || zero;
                                });

                                if (r is not null)
                                {
                                    var (parsed, isZero) = RadioDongleParsers.ParseSonixBatteryResponse(r);
                                    if (parsed.IsValid)
                                        return (parsed, false);
                                    if (isZero)
                                    {
                                        gotZeroHere = true;
                                        sawZero2001 = true;
                                        diagNotes.Add($"MI_{ifaceNum:D2} {iface.UsagePage:X4}:33B 20-01->0%");
                                        if (!ak820ProReceiver)
                                            break;

                                        // The receiver can answer before the keyboard radio has woken.
                                        // Give the keyboard time to respond before the second read.
                                        if (attempt == 0 && ct.WaitHandle.WaitOne(120))
                                            break;
                                    }
                                }
                            }

                            // 2. Single-shot Huafenda / Web-Driver GET_DEVICE_INFO (00 AA 10 18 00 00 00 01)
                            if (!ct.IsCancellationRequested)
                            {
                                var reqSingle = RadioDongleParsers.BuildSonixDeviceInfoRequest(33, address: 0, lastPacket: true, lengthByte: 24);
                                HidNative.HidD_FlushQueue(handle);
                                if (WriteHidOutputWithFallback(handle, reqSingle, 350))
                                {
                                    var rSingle = ReadMatchingPacket(handle, iface.InputReportLength, 600, ct,
                                        pkt => RadioDongleParsers.IsSonixDeviceInfoAckPacket(pkt, 0));

                                    if (rSingle is not null)
                                    {
                                        var parsed = RadioDongleParsers.ParseSonixDeviceInfoResponse(rSingle, fefcMode: false);
                                        if (parsed.IsValid)
                                            return (parsed, false);
                                    }
                                }
                            }

                            // 3. Multi-frame GET_DEVICE_INFO (AK820 Max Plus 0C45:FEFE / AULA F99 MAX / 3-frame 0C45:FEF9)
                            if (!ct.IsCancellationRequested)
                            {
                                var reqInfo0 = RadioDongleParsers.BuildSonixDeviceInfoRequest(33, address: 0, lastPacket: false, lengthByte: 24);
                                HidNative.HidD_FlushQueue(handle);
                                if (WriteHidOutputWithFallback(handle, reqInfo0, 350))
                                {
                                    var r0 = ReadMatchingPacket(handle, iface.InputReportLength, 600, ct,
                                        pkt => RadioDongleParsers.IsSonixDeviceInfoAckPacket(pkt, 0));

                                    if (r0 is not null)
                                    {
                                        var parsed = RadioDongleParsers.ParseSonixDeviceInfoResponse(r0, fefcMode: false);

                                        // Finish 48-byte read cleanly (addr=24, last=1)
                                        var reqInfo24 = RadioDongleParsers.BuildSonixDeviceInfoRequest(33, address: 24, lastPacket: true, lengthByte: 24);
                                        if (WriteHidOutputWithFallback(handle, reqInfo24, 300))
                                        {
                                            ReadMatchingPacket(handle, iface.InputReportLength, 350, ct,
                                                pkt => RadioDongleParsers.IsSonixDeviceInfoAckPacket(pkt, 24));
                                        }

                                        if (parsed.IsValid)
                                            return (parsed, false);
                                    }
                                }
                            }

                            // 4. Session-wrapped GET_DEVICE_INFO (COMMUNICATION_START 0x01 -> GET_DEVICE_INFO -> COMMUNICATION_END 0x02)
                            if (!ct.IsCancellationRequested)
                            {
                                var sessBatt = TrySonixSessionDeviceInfo(handle, iface.InputReportLength, reportLen: 33, lengthByte: 24, ct);
                                if (sessBatt.IsValid)
                                    return (sessBatt, false);
                            }

                            // 5. VIA Custom Value 7 (08 00 07) fallback on FF60:0061
                            if (!gotZeroHere && !ct.IsCancellationRequested)
                            {
                                var viaReq = RadioDongleParsers.BuildViaCustomBatteryRequest(33);
                                HidNative.HidD_FlushQueue(handle);
                                if (WriteHidOutputWithFallback(handle, viaReq, 300))
                                {
                                    var rVia = ReadMatchingPacket(handle, iface.InputReportLength, 450, ct,
                                        pkt => RadioDongleParsers.ParseViaCustomBatteryResponse(pkt).IsValid);

                                    if (rVia is not null)
                                    {
                                        var parsedVia = RadioDongleParsers.ParseViaCustomBatteryResponse(rVia);
                                        if (parsedVia.IsValid)
                                            return (parsedVia, false);
                                    }
                                }
                            }
                        }
                        else if (reportLen == 65)
                        {
                            // --- 65-BYTE SONiX CHANNEL (AK820 Pro 0C45:FEFA / 8009 / FDFD MI_04, AK980 PRO 0C45:8039/FEFE, WEIKAV FEF9) ---

                            // 1. Single-shot 48-byte & 56-byte GET_DEVICE_INFO (00 AA 10 30 00 00 00 01, then 00 AA 10 38 00 00 00 01)
                            foreach (byte lenByte in new byte[] { 0x30, 0x38 })
                            {
                                if (ct.IsCancellationRequested) break;

                                var req65 = RadioDongleParsers.BuildSonixDeviceInfoRequest(65, address: 0, lastPacket: true, lengthByte: lenByte);
                                HidNative.HidD_FlushQueue(handle);
                                if (!WriteHidOutputWithFallback(handle, req65, 350))
                                    break;

                                var r65 = ReadMatchingPacket(handle, iface.InputReportLength, 600, ct,
                                    pkt => RadioDongleParsers.IsSonixDeviceInfoAckPacket(pkt, 0));

                                if (r65 is not null)
                                {
                                    var parsed = RadioDongleParsers.ParseSonixDeviceInfoResponse(r65, fefcMode: false);
                                    if (parsed.IsValid)
                                        return (parsed, false);
                                    diagNotes.Add($"MI_{ifaceNum:D2} {iface.UsagePage:X4}:65B AA10-{lenByte:X2}->mode={r65[25]},lvl={r65[26]}");
                                    break;
                                }
                            }

                            // 2. Session-wrapped 65-byte GET_DEVICE_INFO (COMMUNICATION_START -> AA 10 30 -> COMMUNICATION_END)
                            if (!ct.IsCancellationRequested)
                            {
                                var sessBatt = TrySonixSessionDeviceInfo(handle, iface.InputReportLength, reportLen: 65, lengthByte: 0x30, ct);
                                if (sessBatt.IsValid)
                                    return (sessBatt, false);
                            }

                            // 3. 65-byte 20 01 query (both checksummed and legacy plain 20 01; ignores 0f 01 01 11 junk frames)
                            if (!ct.IsCancellationRequested)
                            {
                                var req65v20 = RadioDongleParsers.BuildSonixBatteryRequest(65);
                                HidNative.HidD_FlushQueue(handle);
                                if (WriteHidOutputWithFallback(handle, req65v20, 350))
                                {
                                    var r20 = ReadMatchingPacket(handle, iface.InputReportLength, 550, ct, pkt =>
                                    {
                                        var (b, zero) = RadioDongleParsers.ParseSonixBatteryResponse(pkt);
                                        return b.IsValid || zero;
                                    });

                                    if (r20 is not null)
                                    {
                                        var (parsed, isZero) = RadioDongleParsers.ParseSonixBatteryResponse(r20);
                                        if (parsed.IsValid)
                                            return (parsed, false);
                                        if (isZero)
                                            sawZero2001 = true;
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        LogService.Warn($"SONiX 2.4G keyboard query warning ({vid:X4}:{pid:X4}): {ex.Message}");
                    }
                }
            }
            finally
            {
                foreach (var ch in companionHandles)
                    ch.Dispose();
            }

            // Log one-time diagnostics for troubleshooting any unresponsive SONiX 0C45 revision
            string diagKey = $"{vid:X4}:{pid:X4}";
            if (vid == RadioDongleParsers.SonixVid && _loggedSonixDiagKeys.Add(diagKey))
            {
                string ifaceSummary = string.Join(", ", interfaces
                    .Where(x => x.UsagePage >= 0xFF00)
                    .Select(x => $"MI_{RadioDongleParsers.ParseUsbInterfaceNumber(x.DevicePath) ?? -1:D2} {x.UsagePage:X4}:{x.Usage:X4} ({x.InputReportLength}/{x.OutputReportLength}/{x.FeatureReportLength})"));
                LogService.Info($"SONiX {diagKey} no battery reading yet. Vendor HID: [{ifaceSummary}]. Notes: [{string.Join("; ", diagNotes)}]");
            }

            return (default, sawZero2001);
        }, ct);
    }

    private static ParsedBattery TryReadSonixLegacyFeatureBattery(HidNative.HidDeviceInfo iface)
    {
        try
        {
            using var handle = HidNative.CreateFile(
                iface.DevicePath, 0,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);

            if (handle.IsInvalid)
                return default;

            int len = Math.Max((int)iface.FeatureReportLength, 65);
            var req = RadioDongleParsers.BuildSonixLegacyFeatureBatteryRequest(len);
            Thread.Sleep(35);
            if (!HidNative.HidD_SetFeature(handle, req, (uint)req.Length))
                return default;

            Thread.Sleep(50);
            var resp = new byte[len];
            resp[0] = 0x00;
            if (!HidNative.HidD_GetFeature(handle, resp, (uint)resp.Length))
                return default;

            return RadioDongleParsers.ParseSonixLegacyFeatureBatteryResponse(resp);
        }
        catch
        {
            return default;
        }
    }

    private static ParsedBattery TrySonixSessionDeviceInfo(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        int inputReportLength,
        int reportLen,
        byte lengthByte,
        CancellationToken ct)
    {
        var startReq = RadioDongleParsers.BuildSonixSessionCommandRequest(0x01, reportLen);
        HidNative.HidD_FlushQueue(handle);
        if (!WriteHidOutputWithFallback(handle, startReq, 300))
            return default;

        // Wait briefly for optional COMMUNICATION_START ack (55 01) — some firmwares ack, some don't
        ReadMatchingPacket(handle, inputReportLength, 200, ct, pkt =>
            (pkt.Length >= 3 && pkt[0] == 0x00 && pkt[1] == 0x55 && pkt[2] == 0x01) ||
            (pkt.Length >= 2 && pkt[0] == 0x55 && pkt[1] == 0x01));

        ParsedBattery result = default;
        var infoReq = RadioDongleParsers.BuildSonixDeviceInfoRequest(reportLen, address: 0, lastPacket: true, lengthByte: lengthByte);
        if (WriteHidOutputWithFallback(handle, infoReq, 350))
        {
            var r = ReadMatchingPacket(handle, inputReportLength, 550, ct,
                pkt => RadioDongleParsers.IsSonixDeviceInfoAckPacket(pkt, 0));
            if (r is not null)
                result = RadioDongleParsers.ParseSonixDeviceInfoResponse(r, fefcMode: false);
        }

        // Always close the read-only session cleanly
        var endReq = RadioDongleParsers.BuildSonixSessionCommandRequest(0x02, reportLen);
        WriteHidOutputWithFallback(handle, endReq, 250);
        return result;
    }

    private static bool WriteHidOutputWithFallback(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        byte[] request,
        int timeoutMs)
    {
        if (HidNative.WriteWithTimeout(handle, request, timeoutMs))
            return true;

        // Fallback to control-pipe HidD_SetOutputReport if interrupt OUT is unavailable on a composite hub
        return HidNative.HidD_SetOutputReport(handle, request, (uint)request.Length);
    }

    private static Task<ParsedBattery> TryReadSonixFefcBatteryAsync(
        List<HidNative.HidDeviceInfo> interfaces,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var candidates = interfaces
                .Where(x => x.UsagePage == 0xFF80 && x.Usage == 0x0001 && x.InputReportLength == 33 && x.OutputReportLength == 33)
                .Take(2);

            foreach (var iface in candidates)
            {
                if (ct.IsCancellationRequested) break;

                var req = RadioDongleParsers.BuildSonixDeviceInfoRequest(33, fefcShort: true);
                for (int attempt = 0; attempt < 2 && !ct.IsCancellationRequested; attempt++)
                {
                    var resp = SendSingleHandleInterruptQuery(
                        iface, req, writeTimeoutMs: 350, readWindowMs: 750, ct,
                        responseMatcher: r => RadioDongleParsers.ParseSonixDeviceInfoResponse(r, fefcMode: true).IsValid,
                        flushInputQueue: true);

                    if (resp is not null)
                    {
                        var parsed = RadioDongleParsers.ParseSonixDeviceInfoResponse(resp, fefcMode: true);
                        if (parsed.IsValid)
                            return parsed;
                    }
                }
            }

            return default;
        }, ct);
    }

    private static Task<ParsedBattery> TryReadSemicoKeyboardBatteryAsync(
        List<HidNative.HidDeviceInfo> interfaces,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var candidates = interfaces
                .Where(x => x.UsagePage == 0xFF02 && x.Usage == 0x0002 && x.InputReportLength == 65 && x.OutputReportLength == 65)
                .OrderByDescending(x =>
                {
                    int? ifaceNum = RadioDongleParsers.ParseUsbInterfaceNumber(x.DevicePath) ??
                                    RadioDongleParsers.ParseUsbInterfaceNumber(x.InstanceId);
                    return ifaceNum is null or 0;
                })
                .Take(2);

            foreach (var iface in candidates)
            {
                if (ct.IsCancellationRequested) break;

                var req = RadioDongleParsers.BuildSemicoBatteryRequest(65);
                bool sawOffline = false;

                var resp = SendSingleHandleInterruptQuery(
                    iface, req, writeTimeoutMs: 450, readWindowMs: 650, ct,
                    responseMatcher: r =>
                    {
                        var (b, offline) = RadioDongleParsers.ParseSemicoBatteryResponse(r);
                        if (offline)
                        {
                            sawOffline = true;
                            return true;
                        }
                        return b.IsValid;
                    },
                    flushInputQueue: true);

                if (sawOffline)
                    return default;

                if (resp is not null)
                {
                    var (parsed, offline) = RadioDongleParsers.ParseSemicoBatteryResponse(resp);
                    if (!offline && parsed.IsValid)
                        return parsed;
                }
            }

            return default;
        }, ct);
    }

    private Task<ParsedBattery> TryReadEvisionBatteryAsync(
        ushort vid,
        ushort pid,
        string? productName,
        List<HidNative.HidDeviceInfo> interfaces,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var candidates = interfaces
                .Where(x => x.UsagePage == 0xFF1C && x.Usage == 0x0092 && x.InputReportLength >= 32 && x.OutputReportLength >= 32)
                .OrderByDescending(x => x.FeatureReportLength == 0)
                .ThenByDescending(x => x.OutputReportLength == 64)
                .Take(2);

            // Pick primary flag: 0x02 for EVision mice (AJ199 Pro / Redragon M999), 0x06 for VGN/VXE keyboards, 0x00 for AJAZZ AK992 & ATK
            bool isMouse = RadioDongleParsers.IsEvisionMousePid(vid, pid);
            bool isVgn = !string.IsNullOrWhiteSpace(productName) &&
                         (productName.Contains("vgn", StringComparison.OrdinalIgnoreCase) ||
                          productName.Contains("vxe", StringComparison.OrdinalIgnoreCase));

            byte[] flags = isMouse
                ? [0x02, 0x00]
                : (isVgn ? [0x06, 0x00] : (pid is 0x5088 or 0x5055 ? [0x00, 0x06] : [0x00]));

            foreach (var iface in candidates)
            {
                if (ct.IsCancellationRequested) break;

                foreach (byte flag in flags)
                {
                    if (ct.IsCancellationRequested) break;

                    ushort seq = (ushort)((Interlocked.Increment(ref _evisionSequence) % 0xFFFE) + 1);
                    var req = RadioDongleParsers.BuildEvisionBatteryRequest(seq, iface.OutputReportLength, flag);
                    bool sawAsleep = false;

                    var resp = SendSingleHandleInterruptQuery(
                        iface, req, writeTimeoutMs: 350, readWindowMs: 1100, ct,
                        responseMatcher: r =>
                        {
                            var (b, asleep) = RadioDongleParsers.ParseEvisionBatteryResponse(r, seq);
                            if (asleep)
                            {
                                sawAsleep = true;
                                return true;
                            }
                            return b.IsValid;
                        },
                        flushInputQueue: true);

                    if (sawAsleep)
                        return default;

                    if (resp is not null)
                    {
                        var (parsed, asleep) = RadioDongleParsers.ParseEvisionBatteryResponse(resp, seq);
                        if (!asleep && parsed.IsValid)
                            return parsed;
                    }
                }
            }

            return default;
        }, ct);
    }

    private static Task<ParsedBattery> TryReadIchipKeyboardBatteryAsync(
        List<HidNative.HidDeviceInfo> interfaces,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var candidates = interfaces
                .Where(x => x.UsagePage == 0xFF00 && x.Usage == 0x0001 && x.InputReportLength == 64 && x.OutputReportLength == 64 && x.FeatureReportLength == 0)
                .Take(2);

            foreach (var iface in candidates)
            {
                if (ct.IsCancellationRequested) break;

                var req = RadioDongleParsers.BuildIchipBatteryRequest(64);
                var resp = SendSingleHandleInterruptQuery(
                    iface, req, writeTimeoutMs: 350, readWindowMs: 550, ct,
                    responseMatcher: r => RadioDongleParsers.ParseIchipBatteryResponse(r).IsValid,
                    flushInputQueue: true);

                if (resp is not null)
                {
                    var parsed = RadioDongleParsers.ParseIchipBatteryResponse(resp);
                    if (parsed.IsValid)
                        return parsed;
                }
            }

            return default;
        }, ct);
    }

    private static ParsedBattery TryReadAkko2420KeyboardBattery(List<HidNative.HidDeviceInfo> interfaces)
    {
        var ctrl = interfaces.FirstOrDefault(x => x.UsagePage == 0x0001 && x.Usage == 0x0006 && x.FeatureReportLength == 65);
        if (ctrl is null)
            return default;

        try
        {
            using var handle = HidNative.CreateFile(
                ctrl.DevicePath, 0,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);

            if (handle.IsInvalid) return default;

            // Query 1: 0x83 status
            var req83 = RadioDongleParsers.BuildAkko2420StatusRequest(65);
            if (HidNative.HidD_SetFeature(handle, req83, (uint)req83.Length))
            {
                for (int i = 0; i < 3; i++)
                {
                    Thread.Sleep(20);
                    var r = new byte[65];
                    if (HidNative.HidD_GetFeature(handle, r, (uint)r.Length))
                    {
                        var p = RadioDongleParsers.ParseAkko2420StatusResponse(r);
                        if (p.IsValid) return p;
                    }
                }
            }

            // Query 2: 0xFD link check -> AA 55, then 0xFB battery read
            var reqFd = new byte[65];
            reqFd[1] = 0xFD;
            if (HidNative.HidD_SetFeature(handle, reqFd, (uint)reqFd.Length))
            {
                bool linked = false;
                for (int i = 0; i < 3; i++)
                {
                    Thread.Sleep(20);
                    var r = new byte[65];
                    if (HidNative.HidD_GetFeature(handle, r, (uint)r.Length) && r[1] == 0xAA && r[2] == 0x55)
                    {
                        linked = true;
                        break;
                    }
                }

                if (linked)
                {
                    var reqFb = new byte[65];
                    reqFb[1] = 0xFB;
                    if (HidNative.HidD_SetFeature(handle, reqFb, (uint)reqFb.Length))
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            Thread.Sleep(20);
                            var r = new byte[65];
                            if (HidNative.HidD_GetFeature(handle, r, (uint)r.Length))
                            {
                                var p = RadioDongleParsers.ParseAkko2420FbBatteryResponse(r);
                                if (p.IsValid) return p;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"25A7:2420 keyboard battery query warning: {ex.Message}");
        }

        return default;
    }

    private static Task<ParsedBattery> TryReadAjazzAj179BatteryAsync(
        List<HidNative.HidDeviceInfo> interfaces,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var candidates = interfaces
                .Where(x => !(x.UsagePage == 0x01 && x.Usage == 0x02) && x.OutputReportLength == 33 && x.InputReportLength >= 32)
                .OrderByDescending(x => x.UsagePage >= 0xFF00)
                .Take(3);

            foreach (var iface in candidates)
            {
                if (ct.IsCancellationRequested) break;

                var req = RadioDongleParsers.BuildAjazzAj179Request(33);
                var resp = SendSingleHandleInterruptQuery(
                    iface, req, writeTimeoutMs: 300, readWindowMs: 750, ct,
                    responseMatcher: r => RadioDongleParsers.ParseAjazzAj179Response(r).IsValid,
                    flushInputQueue: true);

                if (resp is not null)
                {
                    var parsed = RadioDongleParsers.ParseAjazzAj179Response(resp);
                    if (parsed.IsValid)
                        return parsed;
                }
            }

            return default;
        }, ct);
    }

    private static Task<ParsedBattery> TryReadAjazzAj200pBatteryAsync(
        List<HidNative.HidDeviceInfo> interfaces,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var candidates = interfaces
                .Where(x => x.UsagePage == 0xFFA0 && x.Usage == 0x0002 && x.InputReportLength == 128 && x.OutputReportLength == 128)
                .Take(2);

            foreach (var iface in candidates)
            {
                if (ct.IsCancellationRequested) break;

                var req = RadioDongleParsers.BuildAjazzAj200pRequest(128);
                var resp = SendSingleHandleInterruptQuery(
                    iface, req, writeTimeoutMs: 300, readWindowMs: 550, ct,
                    responseMatcher: r => RadioDongleParsers.ParseAjazzAj200pResponse(r).IsValid,
                    flushInputQueue: true);

                if (resp is not null)
                {
                    var parsed = RadioDongleParsers.ParseAjazzAj200pResponse(resp);
                    if (parsed.IsValid)
                        return parsed;
                }
            }

            return default;
        }, ct);
    }

    private static RadioDongleParsers.RongyuanSlotStatus TryReadRongyuanStatus(List<HidNative.HidDeviceInfo> interfaces)
    {
        var ctrl = interfaces
            .Where(x => x.UsagePage == 0xFFFF && x.Usage == 0x0002 && x.FeatureReportLength >= 7)
            .OrderByDescending(x =>
            {
                int? ifaceNum = RadioDongleParsers.ParseUsbInterfaceNumber(x.DevicePath) ??
                                RadioDongleParsers.ParseUsbInterfaceNumber(x.InstanceId);
                return ifaceNum == 2;
            })
            .FirstOrDefault();

        if (ctrl is null)
            return default;

        try
        {
            foreach (uint access in new[] { 0u, HidNative.GENERIC_READ | HidNative.GENERIC_WRITE })
            {
                using var handle = HidNative.CreateFile(
                    ctrl.DevicePath, access,
                    HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                    IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);

                if (handle.IsInvalid)
                    continue;

                int featLen = ctrl.FeatureReportLength;
                var req = RadioDongleParsers.BuildRongyuanStatusRequest(featLen);
                bool anySent = false;

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(50);

                    if (!HidNative.HidD_SetFeature(handle, req, (uint)req.Length))
                        break;

                    anySent = true;
                    Thread.Sleep(25);

                    // Primary: Feature Report ID 0x00 (all Rongyuan receivers)
                    var resp0 = new byte[featLen];
                    resp0[0] = 0x00;
                    if (HidNative.HidD_GetFeature(handle, resp0, (uint)resp0.Length))
                    {
                        var parsed0 = RadioDongleParsers.ParseRongyuanStatusResponse(resp0);
                        if (parsed0.IsValid)
                            return parsed0;
                    }

                    // Secondary: Feature Report ID 0x05 (AJ159 PRO 3151:402D / Kysona 3151:5031)
                    var resp5 = new byte[featLen];
                    resp5[0] = 0x05;
                    if (HidNative.HidD_GetFeature(handle, resp5, (uint)resp5.Length))
                    {
                        var parsed5 = RadioDongleParsers.ParseRongyuanStatusResponse(resp5);
                        if (parsed5.IsValid)
                            return parsed5;
                    }
                }

                if (anySent)
                    break;
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"Rongyuan 2.4G receiver query warning ({ctrl.VendorId:X4}:{ctrl.ProductId:X4}): {ex.Message}");
        }

        return default;
    }

    private async Task PollRongyuanReceiverGroupAsync(
        HidNative.HidDeviceInfo primary,
        List<HidNative.HidDeviceInfo> list,
        string? bestProduct,
        string? bestMfg,
        string fallbackId,
        List<DeviceReading> results,
        CancellationToken ct)
    {
        long nowMs = Environment.TickCount64;
        bool recentlyProbed = _lastProbeAttemptMs.TryGetValue(fallbackId, out long lastProbe) &&
                              (nowMs - lastProbe) < 25_000;

        RadioDongleParsers.RongyuanSlotStatus status;
        if (recentlyProbed && _rongyuanCache.TryGetValue(fallbackId, out var cachedSlot))
        {
            status = cachedSlot;
        }
        else
        {
            _lastProbeAttemptMs[fallbackId] = nowMs;
            status = await Task.Run(() => TryReadRongyuanStatus(list), ct);
            if (status.IsValid)
                _rongyuanCache[fallbackId] = status;
        }

        string kbKey = fallbackId + ":kb";
        string msKey = fallbackId + ":ms";
        const string label = "Rongyuan 2.4 GHz HID";

        ParsedBattery kbBatt = status.KeyboardBattery;
        if (kbBatt.IsValid)
        {
            _idleCache[kbKey] = new CachedRadioReading(kbBatt, label, DateTimeOffset.UtcNow);
        }
        else if (_idleCache.TryGetValue(kbKey, out var kbCached) && kbCached.LastSeenUtc > DateTimeOffset.UtcNow.AddMinutes(-10))
        {
            kbBatt = kbCached.Battery;
        }

        ParsedBattery msBatt = status.MouseBattery;
        if (msBatt.IsValid)
        {
            _idleCache[msKey] = new CachedRadioReading(msBatt, label, DateTimeOffset.UtcNow);
        }
        else if (_idleCache.TryGetValue(msKey, out var msCached) && msCached.LastSeenUtc > DateTimeOffset.UtcNow.AddMinutes(-10))
        {
            msBatt = msCached.Battery;
        }

        bool emitKb = kbBatt.IsValid || status.KeyboardOnline;
        bool emitMs = msBatt.IsValid || status.MouseOnline;

        if (emitKb)
        {
            string kbName = BuildRongyuanSlotName(primary.VendorId, primary.ProductId, bestProduct, DeviceType.Keyboard);
            results.Add(new DeviceReading
            {
                ProviderName = kbBatt.IsValid ? label : UiText.Get("Радиоканал 2.4 ГГц"),
                FallbackId = kbKey,
                ContainerId = primary.ContainerId,
                VendorId = primary.VendorId,
                ProductId = primary.ProductId,
                SerialNumber = primary.SerialNumber,
                Name = kbName,
                NamePriority = 65,
                DeviceType = DeviceType.Keyboard,
                ConnectionType = ConnectionType.Radio24Ghz,
                BatteryPercent = kbBatt.IsValid ? kbBatt.Percent : null,
                BatteryStatus = kbBatt.IsValid ? kbBatt.Status : BatteryStatus.Unknown,
                BatteryConfidence = kbBatt.IsValid ? 95 : 0,
                IsConnected = true,
                IsMultiSlotReceiverChild = true
            });
        }

        if (emitMs)
        {
            string msName = BuildRongyuanSlotName(primary.VendorId, primary.ProductId, bestProduct, DeviceType.Mouse);
            results.Add(new DeviceReading
            {
                ProviderName = msBatt.IsValid ? label : UiText.Get("Радиоканал 2.4 ГГц"),
                FallbackId = msKey,
                ContainerId = primary.ContainerId,
                VendorId = primary.VendorId,
                ProductId = primary.ProductId,
                SerialNumber = primary.SerialNumber,
                Name = msName,
                NamePriority = 65,
                DeviceType = DeviceType.Mouse,
                ConnectionType = ConnectionType.Radio24Ghz,
                BatteryPercent = msBatt.IsValid ? msBatt.Percent : null,
                BatteryStatus = msBatt.IsValid ? msBatt.Status : BatteryStatus.Unknown,
                BatteryConfidence = msBatt.IsValid ? 95 : 0,
                IsConnected = true,
                IsMultiSlotReceiverChild = true
            });
        }

        // Neither slot answered yet (receiver plugged in while device is off/asleep): keep one clean entry
        if (!emitKb && !emitMs)
        {
            DeviceType devType = ClassifyGroup(list, primary.VendorId, primary.ProductId, bestProduct);
            string fallbackName = BuildFriendlyName(primary.VendorId, primary.ProductId, bestProduct, bestMfg, devType);
            results.Add(new DeviceReading
            {
                ProviderName = UiText.Get("Радиоканал 2.4 ГГц"),
                FallbackId = fallbackId,
                ContainerId = primary.ContainerId,
                VendorId = primary.VendorId,
                ProductId = primary.ProductId,
                SerialNumber = primary.SerialNumber,
                Name = fallbackName,
                NamePriority = 65,
                DeviceType = devType,
                ConnectionType = ConnectionType.Radio24Ghz,
                BatteryPercent = null,
                BatteryStatus = BatteryStatus.Unknown,
                BatteryConfidence = 0,
                IsConnected = true
            });
        }
    }

    private static string BuildRongyuanSlotName(ushort vid, ushort pid, string? productName, DeviceType slotType)
    {
        if (slotType == DeviceType.Mouse)
        {
            string? known = RadioDongleParsers.TryGetKnownModelName(vid, pid);
            if (!string.IsNullOrEmpty(known) && !known.Contains("Keyboard", StringComparison.OrdinalIgnoreCase))
                return known;
        }
        else if (vid == RadioDongleParsers.RongyuanAjazzVid && pid == 0x5038)
        {
            return "MonsGeek Wireless Keyboard";
        }

        if (!string.IsNullOrWhiteSpace(productName))
        {
            // Strip generic dongle link words ("AJAZZ 2.4G 8K Receiver" -> "AJAZZ")
            var brandWords = productName.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(w => !w.Equals("2.4G", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("2.4GHz", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("8K", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("4K", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("2K", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("1K", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("Receiver", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("Wireless", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("Dongle", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("USB", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("Keyboard", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("Mouse", StringComparison.OrdinalIgnoreCase) &&
                            !w.Equals("Device", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (brandWords.Length > 0)
            {
                string prefix = string.Join(" ", brandWords);
                return slotType == DeviceType.Keyboard
                    ? $"{prefix} Wireless Keyboard"
                    : $"{prefix} Wireless Mouse";
            }
        }

        return slotType == DeviceType.Keyboard ? "2.4G Wireless Keyboard" : "2.4G Wireless Mouse";
    }

    private static byte[]? ReadMatchingPacket(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        int inputReportLength,
        int readWindowMs,
        CancellationToken ct,
        Func<byte[], bool> matcher)
    {
        var resp = new byte[Math.Max(inputReportLength, 64)];
        var sw = System.Diagnostics.Stopwatch.StartNew();

        while (!ct.IsCancellationRequested && sw.ElapsedMilliseconds < readWindowMs)
        {
            int remain = Math.Max(40, readWindowMs - (int)sw.ElapsedMilliseconds);
            int n = HidNative.ReadWithTimeout(handle, resp, remain);
            if (n <= 0)
                break;

            var packet = resp[..n];
            if (matcher(packet))
                return packet;
        }

        return null;
    }

    private static async Task<ParsedBattery> TryReadQmkRawHidBatteryAsync(List<HidNative.HidDeviceInfo> interfaces, CancellationToken ct)
    {
        var qmkIfaces = interfaces
            .Where(x => x.UsagePage == 0xFF60 && x.OutputReportLength >= 32 && x.InputReportLength >= 32)
            .Take(2);

        foreach (var iface in qmkIfaces)
        {
            if (ct.IsCancellationRequested) break;

            var req = RadioDongleParsers.BuildKeychronRawHidBatteryRequest(iface.OutputReportLength);
            var resp = await SendReadOnlyVendorQueryAsync(
                iface, req, ct,
                responseMatcher: r => RadioDongleParsers.ParseKeychronRawHidBatteryResponse(r).IsValid);

            if (resp is not null)
            {
                var parsed = RadioDongleParsers.ParseKeychronRawHidBatteryResponse(resp);
                if (parsed.IsValid) return parsed;
            }
        }

        return default;
    }

    private static async Task<(ParsedBattery Battery, string ProtocolLabel, bool IsAsleep)> TryReadAuroraPage83BatteryAsync(
        ushort pid,
        List<HidNative.HidDeviceInfo> interfaces,
        CancellationToken ct)
    {
        string label = pid is 0x0047 or 0x0046 or 0x0022 or 0x0021 or 0x003B or 0x003A
            ? "Attack Shark 2.4 GHz HID"
            : "Lamzu Aurora 2.4 GHz HID";

        var rankedVendor = interfaces
            .Where(x => x.UsagePage >= 0xFF00)
            .OrderByDescending(x => ScoreAuroraInterface(pid, x))
            .ToList();

        bool sawAsleep = false;

        // 1. Primary path: 64/65-byte Feature Report 0 (Command 0x83)
        foreach (var iface in rankedVendor.Where(x => x.FeatureReportLength is >= 64 and <= 128).Take(5))
        {
            if (ct.IsCancellationRequested) break;

            var parsed = TryReadLamzuAuroraFeature(iface, pid, out bool ifaceAsleep);
            if (parsed.IsValid)
                return (parsed, label, false);

            if (ifaceAsleep)
            {
                sawAsleep = true;
                break;
            }
        }

        // 2. Interrupt Output/Input fallback if no Feature Report collection answered (and mouse didn't report asleep)
        if (!sawAsleep)
        {
            foreach (var iface in rankedVendor.Where(x => x.OutputReportLength is 64 or 65 && x.InputReportLength is 64 or 65).Take(3))
            {
                if (ct.IsCancellationRequested) break;

                bool unprefixed = iface.OutputReportLength == 64;
                var req = RadioDongleParsers.BuildLamzuAuroraBatteryRequest(iface.OutputReportLength, unprefixed);
                var resp = await SendReadOnlyVendorQueryAsync(
                    iface, req, ct,
                    responseMatcher: r => RadioDongleParsers.ParseLamzuAuroraBatteryResponse(r).IsValid ||
                                          RadioDongleParsers.IsLamzuAuroraAsleepResponse(r));

                if (resp is not null)
                {
                    if (RadioDongleParsers.IsLamzuAuroraAsleepResponse(resp))
                        return (default, label, true);

                    var parsed = RadioDongleParsers.ParseLamzuAuroraBatteryResponse(resp);
                    if (parsed.IsValid)
                        return (parsed, label, false);
                }
            }
        }

        return (default, label, sawAsleep);
    }

    private static int ScoreAuroraInterface(ushort pid, HidNative.HidDeviceInfo iface)
    {
        int score = 0;

        if (pid == 0x0047)
        {
            // Attack Shark R5 Ultra 2.4 GHz dongle prioritizes UsagePage 0xFF00 / Usage 0x0001
            if (iface.UsagePage == 0xFF00) score += 100;
            else if (iface.UsagePage == 0xFFFF) score += 90;

            if (iface.Usage == 0x0001) score += 50;
            else if (iface.Usage == 0x0000) score += 20;
        }
        else
        {
            // Lamzu Maya X, Attack Shark R6/R8, Arbiter Akitsu prioritize UsagePage 0xFFFF then 0xFF00:0001
            if (iface.UsagePage == 0xFFFF) score += 100;
            else if (iface.UsagePage == 0xFF00) score += 85;

            if (iface.Usage == 0x0001) score += 35;
            else if (iface.Usage == 0x0000) score += 25;
        }

        if (iface.FeatureReportLength == 65) score += 25;
        else if (iface.FeatureReportLength == 64) score += 15;

        return score;
    }

    private static ParsedBattery TryReadLamzuAuroraFeature(HidNative.HidDeviceInfo iface, ushort pid, out bool isAsleep)
    {
        isAsleep = false;
        try
        {
            // Try access=0 first (zero lock contention with vendor apps), fall back to GENERIC_READ|WRITE if driver requires it
            foreach (uint desiredAccess in new[] { 0u, HidNative.GENERIC_READ | HidNative.GENERIC_WRITE })
            {
                using var handle = HidNative.CreateFile(
                    iface.DevicePath, desiredAccess,
                    HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                    IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);

                if (handle.IsInvalid)
                    continue;

                int len = iface.FeatureReportLength;
                bool unprefixed = len == 64;
                bool preferSelfTarget = pid is 0x006A or 0x0032 or 0x0054;
                byte[] targets = preferSelfTarget ? [0x00, 0x02] : [0x02, 0x00];

                bool anySetFeatureSucceeded = false;

                foreach (byte target in targets)
                {
                    int attempts = target == targets[0] ? 2 : 1;
                    for (int attempt = 0; attempt < attempts; attempt++)
                    {
                        var req = RadioDongleParsers.BuildLamzuAuroraBatteryRequest(len, unprefixed, target);
                        if (!HidNative.HidD_SetFeature(handle, req, (uint)req.Length))
                            break;

                        anySetFeatureSucceeded = true;
                        Thread.Sleep(attempt == 0 ? 60 : 75);

                        var resp = new byte[len];
                        resp[0] = 0x00;
                        if (!HidNative.HidD_GetFeature(handle, resp, (uint)resp.Length))
                            continue;

                        var parsed = RadioDongleParsers.ParseLamzuAuroraBatteryResponse(resp);
                        if (parsed.IsValid)
                            return parsed;

                        if (RadioDongleParsers.IsLamzuAuroraAsleepResponse(resp))
                        {
                            isAsleep = true;
                            // Allow 2nd attempt in case the mouse just woke on the 1st query; stop after 2nd 0xA0
                            if (attempt + 1 >= attempts)
                                return default;
                        }
                    }

                    if (isAsleep)
                        return default;
                }

                if (anySetFeatureSucceeded)
                    break;
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"Lamzu Aurora / Attack Shark 2.4G battery query warning: {ex.Message}");
        }

        return default;
    }

    private static ParsedBattery TryReadCompxFeature(HidNative.HidDeviceInfo iface, byte[] compxReq)
    {
        try
        {
            using var handle = HidNative.CreateFile(
                iface.DevicePath, 0,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
                IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero);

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

    private static DeviceType ClassifyGroup(List<HidNative.HidDeviceInfo> list, ushort vid, ushort pid, string? productName)
    {
        if (vid == RadioDongleParsers.EightBitDoVid)
            return DeviceType.Gamepad;

        if (RadioDongleParsers.IsMchoseHeadset(vid, pid, productName) ||
            RadioDongleParsers.IsArdorEdgeHeadset(vid, pid, productName))
            return DeviceType.Headphones;

        if (vid == RadioDongleParsers.MchoseKeyboardVid ||
            RadioDongleParsers.IsKnownSonixKeyboardPid(vid, pid) ||
            RadioDongleParsers.IsSemicoKeyboardPid(vid, pid) ||
            RadioDongleParsers.IsEvisionKeyboardPid(vid, pid) ||
            RadioDongleParsers.IsIchipKeyboardPid(vid, pid) ||
            (vid == RadioDongleParsers.AppleSharedDongleVid && pid == 0x024F))
            return DeviceType.Keyboard;

        if (vid is RadioDongleParsers.MchoseRealtekVid or RadioDongleParsers.MchoseG7Vid
                or RadioDongleParsers.LamzuAuroraVid1 or RadioDongleParsers.LamzuAuroraVid2 ||
            RadioDongleParsers.IsMchose4DMousePid(vid, pid) ||
            RadioDongleParsers.IsAjazzMousePid(vid, pid) ||
            RadioDongleParsers.IsEvisionMousePid(vid, pid))
            return DeviceType.Mouse;

        var byName = DeviceClassifier.Classify(productName, vendorId: vid, productId: pid);
        if (byName != DeviceType.Other)
            return byName;

        if (!string.IsNullOrWhiteSpace(productName))
        {
            var n = productName.ToLowerInvariant();
            if (n.Contains("aula", StringComparison.Ordinal) || n.Contains("f75", StringComparison.Ordinal) ||
                n.Contains("f87", StringComparison.Ordinal) || n.Contains("f99", StringComparison.Ordinal) ||
                n.Contains("ak820", StringComparison.Ordinal) || n.Contains("ak992", StringComparison.Ordinal) ||
                n.Contains("ak980", StringComparison.Ordinal) || n.Contains("ak870", StringComparison.Ordinal) ||
                n.Contains("ak680", StringComparison.Ordinal) || n.Contains("ak966", StringComparison.Ordinal) ||
                n.Contains("ak832", StringComparison.Ordinal) || n.Contains("ajazz", StringComparison.Ordinal) ||
                n.Contains("k99", StringComparison.Ordinal))
                return DeviceType.Keyboard;
        }

        if (list.Any(x => x.UsagePage == 0x01 && x.Usage is 0x04 or 0x05)) return DeviceType.Gamepad;
        // Telephony (0x0B) or Consumer Control (0x0C) without Mouse/Keyboard = Wireless Headset
        if (list.Any(x => x.UsagePage is 0x0B or 0x0C) &&
            !list.Any(x => x.UsagePage == 0x01 && x.Usage is 0x02 or 0x06)) return DeviceType.Headphones;
        if (list.Any(x => x.UsagePage == 0x01 && x.Usage == 0x02) &&
            !list.Any(x => x.UsagePage == 0x01 && x.Usage == 0x06)) return DeviceType.Mouse;
        if (list.Any(x => x.UsagePage == 0x01 && x.Usage == 0x06)) return DeviceType.Keyboard;
        if (list.Any(x => x.UsagePage == 0x01 && x.Usage == 0x02)) return DeviceType.Mouse;

        return DeviceType.Other;
    }

    private static string BuildFriendlyName(ushort vid, ushort pid, string? productName, string? mfg, DeviceType type, ushort knownSemicoCablePid = 0)
    {
        string? knownModel = RadioDongleParsers.TryGetKnownModelName(vid, pid);
        if (string.IsNullOrEmpty(knownModel) && vid == RadioDongleParsers.SemicoVid && knownSemicoCablePid != 0)
            knownModel = RadioDongleParsers.TryGetKnownModelName(vid, knownSemicoCablePid);

        if (!string.IsNullOrWhiteSpace(productName))
        {
            string trimmed = productName.Trim();
            bool isGenericReceiverName =
                trimmed.Equals("2.4G Wireless Receiver", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("2.4 Wireless Device", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("2.4G Wireless Device", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("2.4G Dongle", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Wireless Receiver", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("USB Receiver", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("2.4G Wireless", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("USB Gaming Mouse", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("USB Gaming Keyboard", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Compx", StringComparison.OrdinalIgnoreCase);

            if (isGenericReceiverName)
            {
                if (!string.IsNullOrEmpty(knownModel))
                    return knownModel;

                if (type != DeviceType.Other)
                {
                    return type switch
                    {
                        DeviceType.Keyboard => "2.4G Wireless Keyboard",
                        DeviceType.Mouse => "2.4G Wireless Mouse",
                        DeviceType.Headphones => "2.4G Wireless Headset",
                        DeviceType.Gamepad => "2.4G Wireless Gamepad",
                        _ => trimmed
                    };
                }
            }

            if (vid == RadioDongleParsers.ArdorHeadsetVid &&
                trimmed.StartsWith("Edge Wireless", StringComparison.OrdinalIgnoreCase))
            {
                return $"ARDOR {trimmed}";
            }

            return trimmed;
        }

        if (!string.IsNullOrEmpty(knownModel))
            return knownModel;

        string brand = vid switch
        {
            RadioDongleParsers.RazerVid => "Razer",
            RadioDongleParsers.SteelSeriesVid => "SteelSeries",
            RadioDongleParsers.CorsairVid => "Corsair",
            RadioDongleParsers.HyperXKingstonVid or RadioDongleParsers.HyperXHpVid => "HyperX",
            RadioDongleParsers.LamzuAuroraVid1 or RadioDongleParsers.LamzuAuroraVid2 => "Lamzu",
            RadioDongleParsers.MchoseRealtekVid or RadioDongleParsers.MchoseG3Vid
                or RadioDongleParsers.MchoseKeyboardVid or RadioDongleParsers.MchoseV9ProVid
                or RadioDongleParsers.MchoseG7Vid => "MCHOSE",
            RadioDongleParsers.SonixVid or RadioDongleParsers.SemicoVid
                or RadioDongleParsers.AjazzAj179DongleVid or RadioDongleParsers.AjazzAj200pVid => "AJAZZ",
            RadioDongleParsers.EightBitDoVid => "8BitDo",
            RadioDongleParsers.AsusVid => "ASUS ROG",
            RadioDongleParsers.KeychronVid => "Keychron",
            0x24AE => "Rapoo",
            _ => !string.IsNullOrWhiteSpace(mfg) ? mfg.Trim() : "2.4G"
        };

        return $"{brand} {type.ToRussianLabel()}";
    }

    public void Dispose()
    {
    }

    private sealed record CachedRadioReading(ParsedBattery Battery, string ProviderLabel, DateTimeOffset LastSeenUtc);
}
