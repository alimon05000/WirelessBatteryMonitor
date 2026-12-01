using System.IO;
using System.Text;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Native;
using WirelessBatteryMonitor.Services.Providers.Parsers;

namespace WirelessBatteryMonitor.Services.Providers;

/// <summary>
/// Queries Logitech wireless mice, keyboards, and headsets connected via Logitech USB receivers
/// (LIGHTSPEED, Unifying, Logi Bolt) or direct HID++ 2.0 interfaces (VID 0x046D, UsagePage 0xFF00/0xFF43).
/// Arms an overlapped read before writing each HID++ 2.0 request so fast receiver replies are never dropped.
/// </summary>
internal sealed class LogitechHidppProvider : IDeviceProvider
{
    private const byte SoftId = 0x0B; // Unique software ID nibble (1..15) to match our own responses cleanly
    private const byte LongReportId = 0x11;
    private const int LongReportLength = 20;

    private readonly Dictionary<string, CachedLogitechDevice> _slotCache = new(StringComparer.OrdinalIgnoreCase);

    public string Name => "Logitech HID++ 2.0";

    public Task<IReadOnlyList<DeviceReading>> PollAsync(CancellationToken cancellationToken)
        => PollInternalAsync(cancellationToken);

    private async Task<IReadOnlyList<DeviceReading>> PollInternalAsync(CancellationToken cancellationToken)
    {
        var results = new List<DeviceReading>();
        var hidDevices = await Task.Run(() => HidNative.GetCachedHidDevices(), cancellationToken);

        // Pick the 20-byte Long HID++ 2.0 interface (UsagePage 0xFF00 / 0xFF43 / 0xFFA0) per physical receiver/headset/device
        var candidates = hidDevices
            .Where(d => d.VendorId == LogitechHidppParser.LogitechVendorId &&
                        (d.UsagePage == 0xFF00 || d.UsagePage == 0xFF43 || d.UsagePage == 0xFFA0) &&
                        d.InputReportLength == LongReportLength &&
                        d.OutputReportLength == LongReportLength)
            .GroupBy(d => d.ContainerId?.ToString("N") ?? $"{d.ProductId:x4}:{d.SerialNumber}")
            .Select(g => g.First())
            .ToList();

        foreach (var iface in candidates)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            try
            {
                await PollInterfaceAsync(iface, results, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogService.Warn($"Logitech HID++ poll warning ({iface.ProductId:X4}): {ex.Message}");
            }
        }

        return results;
    }

    private async Task PollInterfaceAsync(HidNative.HidDeviceInfo iface, List<DeviceReading> results, CancellationToken cancellationToken)
    {
        // Open separate read and write handles (FILE_SHARE_READ | FILE_SHARE_WRITE) because .NET 8's FileStream
        // serializes concurrent ReadAsync/WriteAsync on a single stream instance. Windows hidclass.sys broadcasts
        // incoming HID++ responses to all open read handles on the same top-level collection.
        using var readHandle = HidNative.CreateFile(
            iface.DevicePath,
            HidNative.GENERIC_READ,
            HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero,
            HidNative.OPEN_EXISTING,
            HidNative.FILE_FLAG_OVERLAPPED,
            IntPtr.Zero);

        using var writeHandle = HidNative.CreateFile(
            iface.DevicePath,
            HidNative.GENERIC_WRITE,
            HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE,
            IntPtr.Zero,
            HidNative.OPEN_EXISTING,
            HidNative.FILE_FLAG_OVERLAPPED,
            IntPtr.Zero);

        if (readHandle.IsInvalid || writeHandle.IsInvalid)
            return;

        using var readStream = new FileStream(readHandle, FileAccess.Read, LongReportLength, isAsync: true);
        using var writeStream = new FileStream(writeHandle, FileAccess.Write, LongReportLength, isAsync: true);

        string receiverKey = iface.ContainerId?.ToString("N") ?? $"{iface.ProductId:x4}";
        bool isReceiver = IsKnownReceiverPid(iface.ProductId) ||
                          (iface.ProductName?.Contains("Receiver", StringComparison.OrdinalIgnoreCase) ?? false) ||
                          (iface.ProductName?.Contains("Lightspeed", StringComparison.OrdinalIgnoreCase) ?? false);

        // Skip purely wired Logitech mice/keyboards (no wireless dongle and not a wireless headset)
        bool isWirelessHeadset = (iface.ProductName?.Contains("Wireless", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                 (iface.ProductName?.Contains("G733", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                 (iface.ProductName?.Contains("G533", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                 (iface.ProductName?.Contains("G535", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                 (iface.ProductName?.Contains("G935", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                 (iface.ProductName?.Contains("G435", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                 (iface.ProductName?.Contains("PRO X", StringComparison.OrdinalIgnoreCase) ?? false);

        if (!isReceiver && !isWirelessHeadset)
            return;

        // For 1-to-1 LIGHTSPEED or multi-device Unifying/Bolt receivers, probe slots 1..6; direct devices use 0xFF.
        byte[] indicesToProbe = isReceiver ? [1, 2, 3, 4, 5, 6] : [0xFF, 1];
        bool isSingleSlot = isReceiver && IsSingleDeviceLightspeedPid(iface.ProductId);

        foreach (byte devIdx in indicesToProbe)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            string slotId = $"logitech:{receiverKey}:slot{devIdx}";

            // Fast-path: if we already queried this mouse/keyboard recently (< 25s ago), return cached reading
            // with ZERO RF packets sent to the wireless receiver (prevents gaming mouse micro-stutter!).
            if (_slotCache.TryGetValue(slotId, out var freshCache) &&
                freshCache.LastBatteryPercent.HasValue &&
                (DateTimeOffset.UtcNow - freshCache.LastSeenUtc).TotalSeconds < 25.0)
            {
                results.Add(new DeviceReading
                {
                    ProviderName = "Logitech HID++ 2.0",
                    FallbackId = slotId,
                    ContainerId = iface.ContainerId,
                    VendorId = iface.VendorId,
                    ProductId = iface.ProductId,
                    Name = freshCache.Name,
                    NamePriority = 95,
                    DeviceType = freshCache.Type,
                    ConnectionType = ConnectionType.Radio24Ghz,
                    BatteryPercent = freshCache.LastBatteryPercent,
                    BatteryStatus = freshCache.LastBatteryStatus,
                    BatteryConfidence = 95,
                    IsConnected = true,
                    IsMultiSlotReceiverChild = isReceiver
                });

                if (devIdx == 0xFF || isSingleSlot)
                    break;
                continue;
            }

            // Ultra-light 1-packet battery refresh when we already cached device Name, Type, and Battery Feature Index!
            if (_slotCache.TryGetValue(slotId, out var known) && known.BatteryFeatureIdx.HasValue)
            {
                var fastBatt = await QueryBatteryFastAsync(readStream, writeStream, devIdx, known.BatteryFeatureIdx.Value, known.BatteryKind, cancellationToken);
                if (fastBatt.IsValid)
                {
                    _slotCache[slotId] = known with
                    {
                        LastBatteryPercent = fastBatt.Percent,
                        LastBatteryStatus = fastBatt.Status,
                        LastSeenUtc = DateTimeOffset.UtcNow
                    };

                    results.Add(new DeviceReading
                    {
                        ProviderName = "Logitech HID++ 2.0",
                        FallbackId = slotId,
                        ContainerId = iface.ContainerId,
                        VendorId = iface.VendorId,
                        ProductId = iface.ProductId,
                        Name = known.Name,
                        NamePriority = 95,
                        DeviceType = known.Type,
                        ConnectionType = ConnectionType.Radio24Ghz,
                        BatteryPercent = fastBatt.Percent,
                        BatteryStatus = fastBatt.Status,
                        BatteryConfidence = 95,
                        IsConnected = true,
                        IsMultiSlotReceiverChild = isReceiver
                    });

                    if (devIdx == 0xFF || isSingleSlot)
                        break;
                    continue;
                }
            }

            var ping = await SendHidpp2RequestAsync(readStream, writeStream, devIdx, featureIdx: 0x00, funcId: 0x01, args: [0x00, 0x00, 0xAA], timeoutMs: 220, cancellationToken);
            if (!ping.Success)
            {
                // Error 0x09 = invalid device index; or if slot 2 times out on a single-slot LIGHTSPEED dongle, stop probing empty slots
                if (devIdx >= 2 && (ping.Hidpp1ErrorCode == 0x09 || isSingleSlot))
                    break;

                // If slot was previously seen in this session:
                // - On brief RF idle sleep (error 0x08) within 15 minutes while receiver is still plugged in,
                //   preserve the last valid battery reading so the taskbar pill doesn't flicker while watching video.
                // - Otherwise honestly report it as disconnected with unknown battery.
                if (_slotCache.TryGetValue(slotId, out var cached))
                {
                    bool briefIdleSleep = ping.Hidpp1ErrorCode == 0x08 &&
                                          cached.LastSeenUtc > DateTimeOffset.UtcNow.AddMinutes(-15);

                    results.Add(new DeviceReading
                    {
                        ProviderName = "Logitech HID++ 2.0",
                        FallbackId = slotId,
                        ContainerId = iface.ContainerId,
                        VendorId = iface.VendorId,
                        ProductId = iface.ProductId,
                        Name = cached.Name,
                        NamePriority = 90,
                        DeviceType = cached.Type,
                        ConnectionType = ConnectionType.Radio24Ghz,
                        BatteryPercent = briefIdleSleep ? cached.LastBatteryPercent : null,
                        BatteryStatus = briefIdleSleep ? cached.LastBatteryStatus : BatteryStatus.Unknown,
                        BatteryConfidence = briefIdleSleep && cached.LastBatteryPercent.HasValue ? 90 : 0,
                        IsConnected = briefIdleSleep,
                        IsMultiSlotReceiverChild = isReceiver
                    });
                }

                continue;
            }

            string devName;
            DeviceType devType;
            if (_slotCache.TryGetValue(slotId, out var existingMeta))
            {
                devName = existingMeta.Name;
                devType = existingMeta.Type;
            }
            else
            {
                (devName, devType) = await ReadDeviceNameAndTypeAsync(readStream, writeStream, devIdx, iface.ProductName, cancellationToken);
            }

            var (battery, battFeatIdx, battKind) = await QueryBatteryWithMetaAsync(readStream, writeStream, devIdx, cancellationToken);

            _slotCache[slotId] = new CachedLogitechDevice(
                devName,
                devType,
                battery.IsValid ? battery.Percent : null,
                battery.IsValid ? battery.Status : BatteryStatus.Unknown,
                DateTimeOffset.UtcNow,
                battFeatIdx,
                battKind);

            results.Add(new DeviceReading
            {
                ProviderName = "Logitech HID++ 2.0",
                FallbackId = slotId,
                ContainerId = iface.ContainerId,
                VendorId = iface.VendorId,
                ProductId = iface.ProductId,
                Name = devName,
                NamePriority = 95,
                DeviceType = devType,
                ConnectionType = ConnectionType.Radio24Ghz,
                BatteryPercent = battery.IsValid ? battery.Percent : null,
                BatteryStatus = battery.IsValid ? battery.Status : BatteryStatus.Unknown,
                BatteryConfidence = battery.IsValid ? 95 : 0,
                IsConnected = true,
                IsMultiSlotReceiverChild = isReceiver
            });

            if (devIdx == 0xFF || isSingleSlot)
                break;
        }
    }

    private static async Task<(string Name, DeviceType Type)> ReadDeviceNameAndTypeAsync(
        FileStream readStream,
        FileStream writeStream,
        byte devIdx,
        string? fallbackProductName,
        CancellationToken ct)
    {
        string name = string.IsNullOrWhiteSpace(fallbackProductName) ? "Logitech Wireless Device" : fallbackProductName;
        DeviceType type = DeviceType.Other;

        byte? nameFeatIdx = await ResolveFeatureIndexAsync(readStream, writeStream, devIdx, LogitechHidppParser.FeatureDeviceName, ct);
        if (nameFeatIdx.HasValue)
        {
            var countResp = await SendHidpp2RequestAsync(readStream, writeStream, devIdx, nameFeatIdx.Value, funcId: 0x00, args: [], timeoutMs: 220, ct);
            if (countResp.Success && countResp.Parameters.Length >= 1)
            {
                int totalLen = Math.Min((int)countResp.Parameters[0], 64);
                if (totalLen > 0)
                {
                    var nameBytes = new List<byte>(totalLen);
                    for (int offset = 0; offset < totalLen; offset += 16)
                    {
                        var chunk = await SendHidpp2RequestAsync(readStream, writeStream, devIdx, nameFeatIdx.Value, funcId: 0x01, args: [(byte)offset], timeoutMs: 220, ct);
                        if (!chunk.Success)
                            break;

                        int take = Math.Min(16, totalLen - offset);
                        for (int i = 0; i < take && i < chunk.Parameters.Length; i++)
                        {
                            if (chunk.Parameters[i] != 0)
                                nameBytes.Add(chunk.Parameters[i]);
                        }
                    }

                    var parsedName = Encoding.UTF8.GetString(nameBytes.ToArray()).Trim();
                    if (!string.IsNullOrWhiteSpace(parsedName))
                        name = parsedName;
                }
            }

            var typeResp = await SendHidpp2RequestAsync(readStream, writeStream, devIdx, nameFeatIdx.Value, funcId: 0x02, args: [], timeoutMs: 220, ct);
            if (typeResp.Success && typeResp.Parameters.Length >= 1)
            {
                type = LogitechHidppParser.MapDeviceType(typeResp.Parameters[0]);
            }
        }

        if (type == DeviceType.Other)
            type = DeviceClassifier.Classify(name);

        return (name, type);
    }

    private enum LogitechBatteryFeatureKind : byte
    {
        None = 0,
        Unified1004 = 1,
        Status1000 = 2,
        Voltage1001 = 3
    }

    private static async Task<ParsedBattery> QueryBatteryFastAsync(
        FileStream readStream,
        FileStream writeStream,
        byte devIdx,
        byte featIdx,
        LogitechBatteryFeatureKind kind,
        CancellationToken ct)
    {
        byte funcId = kind == LogitechBatteryFeatureKind.Unified1004 ? (byte)0x01 : (byte)0x00;
        var resp = await SendHidpp2RequestAsync(readStream, writeStream, devIdx, featIdx, funcId, args: [], timeoutMs: 220, ct);
        if (!resp.Success)
            return default;

        return kind switch
        {
            LogitechBatteryFeatureKind.Unified1004 => LogitechHidppParser.ParseUnifiedBattery(resp.Parameters),
            LogitechBatteryFeatureKind.Status1000 => LogitechHidppParser.ParseBatteryStatus(resp.Parameters),
            LogitechBatteryFeatureKind.Voltage1001 => LogitechHidppParser.ParseBatteryVoltage(resp.Parameters),
            _ => default
        };
    }

    private static async Task<(ParsedBattery Battery, byte? FeatureIdx, LogitechBatteryFeatureKind Kind)> QueryBatteryWithMetaAsync(
        FileStream readStream, FileStream writeStream, byte devIdx, CancellationToken ct)
    {
        // 1. Unified Battery (0x1004)
        byte? unifiedIdx = await ResolveFeatureIndexAsync(readStream, writeStream, devIdx, LogitechHidppParser.FeatureUnifiedBattery, ct);
        if (unifiedIdx.HasValue)
        {
            var resp = await SendHidpp2RequestAsync(readStream, writeStream, devIdx, unifiedIdx.Value, funcId: 0x01, args: [], timeoutMs: 240, ct);
            if (resp.Success)
            {
                var parsed = LogitechHidppParser.ParseUnifiedBattery(resp.Parameters);
                if (parsed.IsValid) return (parsed, unifiedIdx, LogitechBatteryFeatureKind.Unified1004);
            }
        }

        // 2. Battery Status (0x1000)
        byte? statusIdx = await ResolveFeatureIndexAsync(readStream, writeStream, devIdx, LogitechHidppParser.FeatureBatteryStatus, ct);
        if (statusIdx.HasValue)
        {
            var resp = await SendHidpp2RequestAsync(readStream, writeStream, devIdx, statusIdx.Value, funcId: 0x00, args: [], timeoutMs: 240, ct);
            if (resp.Success)
            {
                var parsed = LogitechHidppParser.ParseBatteryStatus(resp.Parameters);
                if (parsed.IsValid) return (parsed, statusIdx, LogitechBatteryFeatureKind.Status1000);
            }
        }

        // 3. Battery Voltage (0x1001)
        byte? voltageIdx = await ResolveFeatureIndexAsync(readStream, writeStream, devIdx, LogitechHidppParser.FeatureBatteryVoltage, ct);
        if (voltageIdx.HasValue)
        {
            var resp = await SendHidpp2RequestAsync(readStream, writeStream, devIdx, voltageIdx.Value, funcId: 0x00, args: [], timeoutMs: 240, ct);
            if (resp.Success)
            {
                var parsed = LogitechHidppParser.ParseBatteryVoltage(resp.Parameters);
                if (parsed.IsValid) return (parsed, voltageIdx, LogitechBatteryFeatureKind.Voltage1001);
            }
        }

        return (default, null, LogitechBatteryFeatureKind.None);
    }

    private static async Task<byte?> ResolveFeatureIndexAsync(FileStream readStream, FileStream writeStream, byte devIdx, ushort featureId, CancellationToken ct)
    {
        var resp = await SendHidpp2RequestAsync(
            readStream,
            writeStream,
            devIdx,
            featureIdx: 0x00,
            funcId: 0x00,
            args: [(byte)(featureId >> 8), (byte)(featureId & 0xFF)],
            timeoutMs: 220,
            ct);

        if (resp.Success && resp.Parameters.Length >= 1 && resp.Parameters[0] != 0)
            return resp.Parameters[0];

        return null;
    }

    private readonly record struct HidppResponse(bool Success, byte[] Parameters, byte Hidpp1ErrorCode);

    private static async Task<HidppResponse> SendHidpp2RequestAsync(
        FileStream readStream,
        FileStream writeStream,
        byte devIdx,
        byte featureIdx,
        byte funcId,
        byte[] args,
        int timeoutMs,
        CancellationToken ct)
    {
        var request = new byte[LongReportLength];
        request[0] = LongReportId;
        request[1] = devIdx;
        request[2] = featureIdx;
        request[3] = (byte)((funcId << 4) | (SoftId & 0x0F));
        for (int i = 0; i < args.Length && (4 + i) < request.Length; i++)
        {
            request[4 + i] = args[i];
        }

        using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        reqCts.CancelAfter(timeoutMs);

        var readBuf = new byte[LongReportLength];

        // Arm the overlapped read on readStream BEFORE writing on writeStream (full-duplex, zero lock contention)
        Task<int> readTask = readStream.ReadAsync(readBuf, 0, readBuf.Length, reqCts.Token);
        await writeStream.WriteAsync(request, 0, request.Length, reqCts.Token);

        while (!reqCts.IsCancellationRequested)
        {
            int read;
            try
            {
                read = await readTask;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new HidppResponse(false, Array.Empty<byte>(), 0);
            }

            if (read >= 7 && readBuf[1] == devIdx)
            {
                // HID++ 1.0 error packet (0x8F)
                if (readBuf[2] == 0x8F)
                {
                    byte errCode = read > 5 ? readBuf[5] : (byte)0;
                    return new HidppResponse(false, Array.Empty<byte>(), errCode);
                }

                // HID++ 2.0 error packet (0xFF)
                if (readBuf[2] == 0xFF && readBuf[3] == featureIdx && (readBuf[4] & 0x0F) == SoftId)
                {
                    return new HidppResponse(false, Array.Empty<byte>(), 0xFF);
                }

                // Matching HID++ 2.0 response
                if (readBuf[2] == featureIdx && (readBuf[3] & 0x0F) == SoftId)
                {
                    var parameters = new byte[read - 4];
                    Array.Copy(readBuf, 4, parameters, 0, parameters.Length);
                    return new HidppResponse(true, parameters, 0);
                }
            }

            // Unrelated notification packet; keep reading until timeout
            readTask = readStream.ReadAsync(readBuf, 0, readBuf.Length, reqCts.Token);
        }

        return new HidppResponse(false, Array.Empty<byte>(), 0);
    }

    private static bool IsKnownReceiverPid(ushort pid) => pid is
        0xC52B or 0xC52F or 0xC531 or 0xC532 or 0xC534 or 0xC537 or
        0xC539 or 0xC53A or 0xC53D or 0xC53F or 0xC541 or 0xC545 or
        0xC547 or 0xC548 or 0xC54D;

    private static bool IsSingleDeviceLightspeedPid(ushort pid) => pid is
        0xC539 or 0xC53A or 0xC53D or 0xC53F or 0xC541 or 0xC545 or 0xC547;

    public void Dispose()
    {
    }

    private sealed record CachedLogitechDevice(
        string Name,
        DeviceType Type,
        int? LastBatteryPercent,
        BatteryStatus LastBatteryStatus,
        DateTimeOffset LastSeenUtc,
        byte? BatteryFeatureIdx,
        LogitechBatteryFeatureKind BatteryKind);
}
