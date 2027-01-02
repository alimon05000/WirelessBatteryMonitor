using WirelessBatteryMonitor.Localization;
using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Text;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.PcRgb;

/// <summary>
/// Pure native C# binary TCP client for the OpenRGB SDK protocol (versions 0..4, compatible with OpenRGB 0.7 through 1.1+).
/// Zero external NuGet dependencies; safe async locking; gracefully ignores asynchronous server notifications.
/// </summary>
public sealed class OpenRgbSdkClient : IDisposable
{
    public const uint MaxSupportedClientProtocolVersion = 4;
    public const int DefaultPort = 6742;

    // Official OpenRGB NetworkProtocol.h packet IDs
    public const uint PacketRequestControllerCount = 0;
    public const uint PacketRequestControllerData = 1;
    public const uint PacketRequestProtocolVersion = 40;
    public const uint PacketSetClientName = 50;
    public const uint PacketDeviceListUpdated = 100;
    public const uint PacketDetectionStarted = 101;
    public const uint PacketDetectionProgress = 102;
    public const uint PacketDetectionComplete = 103;
    public const uint PacketResizeZone = 1000;
    public const uint PacketUpdateLeds = 1050;
    public const uint PacketUpdateZoneLeds = 1051;
    public const uint PacketUpdateSingleLed = 1052;
    public const uint PacketSetCustomMode = 1100;
    public const uint PacketUpdateMode = 1101;
    public const uint PacketSaveMode = 1102;

    private static readonly byte[] MagicBytes = [(byte)'O', (byte)'R', (byte)'G', (byte)'B'];

    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private bool _disposed;

    public bool IsConnected => !_disposed && _tcp?.Connected == true && _stream is not null;
    public uint ProtocolVersion { get; private set; }
    public string ConnectedEndpoint { get; private set; } = string.Empty;

    public event EventHandler? DeviceListUpdatedByServer;

    public async Task<bool> ConnectAsync(string host = "127.0.0.1", int port = DefaultPort, string clientName = "WirelessBatteryMonitor", int timeoutMs = 1500, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            DisconnectInternal();

            var tcp = new TcpClient { NoDelay = true };
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);

            try
            {
                await tcp.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
            }
            catch
            {
                tcp.Dispose();
                return false;
            }

            _tcp = tcp;
            _stream = tcp.GetStream();
            _stream.ReadTimeout = 2500;
            _stream.WriteTimeout = 1500;
            ConnectedEndpoint = $"{host}:{port}";

            // 1. Negotiate protocol version (up to v4 for maximum compatibility across OpenRGB 0.7..1.1 without v6 ACKs)
            uint negotiated = 0;
            try
            {
                var reqVer = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(reqVer, MaxSupportedClientProtocolVersion);
                await SendPacketNoLockAsync(0, PacketRequestProtocolVersion, reqVer, timeoutCts.Token).ConfigureAwait(false);
                var reply = await ReadExpectedReplyNoLockAsync(PacketRequestProtocolVersion, timeoutCts.Token).ConfigureAwait(false);
                if (reply.Length >= 4)
                {
                    uint serverVer = BinaryPrimitives.ReadUInt32LittleEndian(reply);
                    negotiated = Math.Min(MaxSupportedClientProtocolVersion, serverVer);
                }
            }
            catch
            {
                negotiated = 0;
            }

            ProtocolVersion = negotiated;

            // 2. Register friendly client name shown in OpenRGB SDK Server tab
            byte[] nameBytes = Encoding.UTF8.GetBytes(clientName + "\0");
            await SendPacketNoLockAsync(0, PacketSetClientName, nameBytes, timeoutCts.Token).ConfigureAwait(false);

            return true;
        }
        catch
        {
            DisconnectInternal();
            return false;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public void Disconnect()
    {
        _ioLock.Wait();
        try
        {
            DisconnectInternal();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<IReadOnlyList<PcRgbDeviceDescriptor>> GetAllControllersAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsConnected)
                return Array.Empty<PcRgbDeviceDescriptor>();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(5000);

            await SendPacketNoLockAsync(0, PacketRequestControllerCount, ReadOnlyMemory<byte>.Empty, timeoutCts.Token).ConfigureAwait(false);
            byte[] countPayload = await ReadExpectedReplyNoLockAsync(PacketRequestControllerCount, timeoutCts.Token).ConfigureAwait(false);
            if (countPayload.Length < 4)
                return Array.Empty<PcRgbDeviceDescriptor>();

            uint count = BinaryPrimitives.ReadUInt32LittleEndian(countPayload);
            if (count == 0 || count > 256)
                return Array.Empty<PcRgbDeviceDescriptor>();

            var result = new List<PcRgbDeviceDescriptor>((int)count);
            byte[] verArg = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(verArg, ProtocolVersion);

            for (uint i = 0; i < count; i++)
            {
                ReadOnlyMemory<byte> reqPayload = ProtocolVersion >= 1 ? verArg : ReadOnlyMemory<byte>.Empty;
                await SendPacketNoLockAsync(i, PacketRequestControllerData, reqPayload, timeoutCts.Token).ConfigureAwait(false);
                byte[] devPayload = await ReadExpectedReplyNoLockAsync(PacketRequestControllerData, timeoutCts.Token).ConfigureAwait(false);

                var parsed = ParseControllerData(devPayload, ProtocolVersion, (int)i);
                if (parsed is not null)
                    result.Add(parsed);
            }

            return result;
        }
        catch (Exception ex)
        {
            LogService.Warn($"OpenRGB SDK enumeration error: {ex.Message}");
            DisconnectInternal();
            return Array.Empty<PcRgbDeviceDescriptor>();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> SetCustomModeAsync(int controllerIndex, CancellationToken ct = default)
    {
        if (controllerIndex < 0) return false;
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsConnected) return false;
            await SendPacketNoLockAsync((uint)controllerIndex, PacketSetCustomMode, ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            DisconnectInternal();
            return false;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> UpdateLedsAsync(int controllerIndex, ReadOnlyMemory<PcRgbColor> colors, CancellationToken ct = default)
    {
        if (controllerIndex < 0 || colors.IsEmpty) return false;
        byte[] payload = BuildUpdateLedsPayload(colors.Span);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsConnected) return false;
            await SendPacketNoLockAsync((uint)controllerIndex, PacketUpdateLeds, payload, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            DisconnectInternal();
            return false;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> UpdateZoneLedsAsync(int controllerIndex, int zoneIndex, ReadOnlyMemory<PcRgbColor> colors, CancellationToken ct = default)
    {
        if (controllerIndex < 0 || zoneIndex < 0 || colors.IsEmpty) return false;
        byte[] payload = BuildUpdateZoneLedsPayload(zoneIndex, colors.Span);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsConnected) return false;
            await SendPacketNoLockAsync((uint)controllerIndex, PacketUpdateZoneLeds, payload, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            DisconnectInternal();
            return false;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> ResizeZoneAsync(int controllerIndex, int zoneIndex, int newSize, CancellationToken ct = default)
    {
        if (controllerIndex < 0 || zoneIndex < 0 || newSize < 0) return false;
        byte[] payload = BuildResizeZonePayload(zoneIndex, newSize);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsConnected) return false;
            await SendPacketNoLockAsync((uint)controllerIndex, PacketResizeZone, payload, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            DisconnectInternal();
            return false;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> UpdateModeAsync(int controllerIndex, PcRgbHardwareModeInfo mode, bool saveToFlash = false, CancellationToken ct = default)
    {
        if (controllerIndex < 0) return false;
        byte[] payload = BuildUpdateModePayload(mode, ProtocolVersion);
        uint pktId = saveToFlash ? PacketSaveMode : PacketUpdateMode;

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsConnected) return false;
            await SendPacketNoLockAsync((uint)controllerIndex, pktId, payload, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            DisconnectInternal();
            return false;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    // ==================== PURE BINARY SERIALIZERS & PARSERS (UNIT TESTABLE) ====================

    public static byte[] BuildPacketHeader(uint deviceIndex, uint packetId, uint payloadSize)
    {
        var header = new byte[16];
        MagicBytes.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), deviceIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), packetId);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), payloadSize);
        return header;
    }

    public static byte[] BuildUpdateLedsPayload(ReadOnlySpan<PcRgbColor> colors)
    {
        ushort count = (ushort)Math.Min(colors.Length, ushort.MaxValue);
        uint totalSize = (uint)(4 + 2 + count * 4);
        var buf = new byte[totalSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), totalSize);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), count);
        for (int i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(6 + i * 4, 4), colors[i].ToOpenRgbUint32());
        }
        return buf;
    }

    public static byte[] BuildUpdateZoneLedsPayload(int zoneIndex, ReadOnlySpan<PcRgbColor> colors)
    {
        ushort count = (ushort)Math.Min(colors.Length, ushort.MaxValue);
        uint totalSize = (uint)(4 + 4 + 2 + count * 4);
        var buf = new byte[totalSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), totalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), (uint)zoneIndex);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8, 2), count);
        for (int i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(10 + i * 4, 4), colors[i].ToOpenRgbUint32());
        }
        return buf;
    }

    public static byte[] BuildResizeZonePayload(int zoneIndex, int newSize)
    {
        var buf = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), zoneIndex);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4, 4), newSize);
        return buf;
    }

    public static byte[] BuildUpdateModePayload(PcRgbHardwareModeInfo mode, uint protocolVersion)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes((mode.Name ?? string.Empty) + "\0");
        ushort nameLen = (ushort)nameBytes.Length;
        ushort numColors = (ushort)Math.Min(mode.Colors.Count, ushort.MaxValue);

        using var ms = new MemoryStream(128);
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        bw.Write(0u); // placeholder for total data_size
        bw.Write(mode.Index); // int32 mode_idx

        // Mode description block matching RGBController::GetModeDescriptionData
        bw.Write(nameLen);
        bw.Write(nameBytes);
        bw.Write(mode.RawValue);
        bw.Write(mode.Flags);
        bw.Write(mode.SpeedMin);
        bw.Write(mode.SpeedMax);
        if (protocolVersion >= 3)
        {
            bw.Write(mode.BrightnessMin);
            bw.Write(mode.BrightnessMax);
        }
        bw.Write(mode.ColorsMin);
        bw.Write(mode.ColorsMax);
        bw.Write(mode.Speed);
        if (protocolVersion >= 3)
        {
            bw.Write(mode.Brightness);
        }
        bw.Write(mode.Direction);
        bw.Write(mode.ColorMode);
        bw.Write(numColors);
        for (int i = 0; i < numColors; i++)
        {
            bw.Write(mode.Colors[i].ToOpenRgbUint32());
        }

        byte[] result = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(0, 4), (uint)result.Length);
        return result;
    }

    public static PcRgbDeviceDescriptor? ParseControllerData(byte[] payload, uint protocolVersion, int controllerIndex)
    {
        if (payload is null || payload.Length < 12)
            return null;

        try
        {
            int pos = 0;
            _ = ReadUInt32(payload, ref pos); // data_size
            int rawDeviceType = ReadInt32(payload, ref pos);
            string name = ReadOpenRgbString(payload, ref pos);
            string vendor = protocolVersion >= 1 ? ReadOpenRgbString(payload, ref pos) : string.Empty;
            string description = ReadOpenRgbString(payload, ref pos);
            _ = ReadOpenRgbString(payload, ref pos); // version
            _ = ReadOpenRgbString(payload, ref pos); // serial
            string location = ReadOpenRgbString(payload, ref pos);

            ushort numModes = ReadUInt16(payload, ref pos);
            int activeMode = ReadInt32(payload, ref pos);
            var modes = new List<PcRgbHardwareModeInfo>(numModes);

            for (int m = 0; m < numModes; m++)
            {
                string modeName = ReadOpenRgbString(payload, ref pos);
                int modeValue = ReadInt32(payload, ref pos);
                uint modeFlags = ReadUInt32(payload, ref pos);
                uint speedMin = ReadUInt32(payload, ref pos);
                uint speedMax = ReadUInt32(payload, ref pos);
                uint brightnessMin = protocolVersion >= 3 ? ReadUInt32(payload, ref pos) : 0;
                uint brightnessMax = protocolVersion >= 3 ? ReadUInt32(payload, ref pos) : 0;
                uint colorsMin = ReadUInt32(payload, ref pos);
                uint colorsMax = ReadUInt32(payload, ref pos);
                uint speed = ReadUInt32(payload, ref pos);
                uint brightness = protocolVersion >= 3 ? ReadUInt32(payload, ref pos) : 0;
                uint direction = ReadUInt32(payload, ref pos);
                uint colorMode = ReadUInt32(payload, ref pos);
                ushort modeColorCount = ReadUInt16(payload, ref pos);
                var modeColors = new List<PcRgbColor>(modeColorCount);
                for (int c = 0; c < modeColorCount; c++)
                    modeColors.Add(PcRgbColor.FromOpenRgbUint32(ReadUInt32(payload, ref pos)));

                modes.Add(new PcRgbHardwareModeInfo(
                    Index: m,
                    Name: modeName,
                    Flags: modeFlags,
                    SpeedMin: speedMin,
                    SpeedMax: speedMax,
                    Speed: speed,
                    BrightnessMin: brightnessMin,
                    BrightnessMax: brightnessMax,
                    Brightness: brightness,
                    Direction: direction,
                    ColorMode: colorMode,
                    ColorsMin: colorsMin,
                    ColorsMax: colorsMax,
                    Colors: modeColors,
                    RawValue: modeValue));
            }

            ushort numZones = ReadUInt16(payload, ref pos);
            var zones = new List<PcRgbZoneInfo>(numZones);
            int ledCursor = 0;

            for (int z = 0; z < numZones; z++)
            {
                string zoneName = ReadOpenRgbString(payload, ref pos);
                int zoneType = ReadInt32(payload, ref pos);
                uint ledsMin = ReadUInt32(payload, ref pos);
                uint ledsMax = ReadUInt32(payload, ref pos);
                uint ledsCount = ReadUInt32(payload, ref pos);

                ushort matrixMapSize = ReadUInt16(payload, ref pos);
                pos += matrixMapSize; // safely skip matrix map bytes

                if (protocolVersion >= 4)
                {
                    ushort numSegments = ReadUInt16(payload, ref pos);
                    for (int s = 0; s < numSegments; s++)
                    {
                        _ = ReadOpenRgbString(payload, ref pos); // segment name
                        pos += 12; // type(4) + start_idx(4) + leds_count(4)
                    }
                }

                zones.Add(new PcRgbZoneInfo(
                    Index: z,
                    Name: string.IsNullOrWhiteSpace(zoneName) ? UiText.Format("Зона {0}", z + 1) : zoneName,
                    LedStartIndex: ledCursor,
                    LedCount: (int)ledsCount,
                    LedsMin: (int)ledsMin,
                    LedsMax: (int)ledsMax,
                    ZoneType: zoneType));

                ledCursor += (int)ledsCount;
            }

            ushort numLeds = ReadUInt16(payload, ref pos);
            for (int l = 0; l < numLeds; l++)
            {
                _ = ReadOpenRgbString(payload, ref pos); // LED name
                pos += 4; // LED value (uint32)
            }

            ushort numColors = ReadUInt16(payload, ref pos);
            pos += numColors * 4;

            bool supportsDirect = modes.Any(m =>
                m.Name.Equals("Direct", StringComparison.OrdinalIgnoreCase) ||
                m.HasPerLedColor);

            bool supportsSave = modes.Any(m => m.SupportsManualSave);
            var category = MapOpenRgbCategory(rawDeviceType, name, description);
            (ushort vid, ushort pid) = TryExtractUsbVidPid(location);

            string safeName = string.IsNullOrWhiteSpace(name) ? $"OpenRGB #{controllerIndex + 1}" : name.Trim();
            string stableId = $"openrgb:{controllerIndex}:{SanitizeIdPart(safeName)}:{SanitizeIdPart(location)}";

            return new PcRgbDeviceDescriptor
            {
                Id = stableId,
                Backend = PcRgbBackendKind.OpenRgbSdk,
                Category = category,
                Name = safeName,
                Vendor = vendor.Trim(),
                Description = description.Trim(),
                Location = location.Trim(),
                LedCount = Math.Max(numLeds, ledCursor),
                Zones = zones,
                HardwareModes = modes,
                ActiveHardwareModeIndex = Math.Clamp(activeMode, 0, Math.Max(0, modes.Count - 1)),
                SupportsDirectMode = supportsDirect,
                SupportsHardwareModes = modes.Count > 0,
                SupportsSaveToFlash = supportsSave,
                OpenRgbIndex = controllerIndex,
                NativeId = location,
                UsbVendorId = vid,
                UsbProductId = pid
            };
        }
        catch (Exception ex)
        {
            LogService.Warn($"Failed to parse OpenRGB controller #{controllerIndex}: {ex.Message}");
            return null;
        }
    }

    internal static PcRgbDeviceCategory MapOpenRgbCategory(int openRgbType, string name, string description)
    {
        string combined = $"{name} {description}".ToLowerInvariant();

        return openRgbType switch
        {
            0 => PcRgbDeviceCategory.Motherboard,
            1 => PcRgbDeviceCategory.Ram,
            2 => PcRgbDeviceCategory.Gpu,
            3 => combined.Contains("fan") || combined.Contains("hub") || combined.Contains("argb")
                ? PcRgbDeviceCategory.FansAndArgb
                : PcRgbDeviceCategory.Cooler,
            4 => combined.Contains("fan") || combined.Contains("hub") || combined.Contains("commander") || combined.Contains("uni")
                ? PcRgbDeviceCategory.FansAndArgb
                : PcRgbDeviceCategory.LedStrip,
            5 or 6 or 7 or 8 or 9 or 10 or 16 or 17 or 18 => PcRgbDeviceCategory.Peripheral,
            11 or 12 => PcRgbDeviceCategory.Light,
            15 => PcRgbDeviceCategory.Case,
            _ => combined.Contains("fan") || combined.Contains("argb") || combined.Contains("hub")
                ? PcRgbDeviceCategory.FansAndArgb
                : PcRgbDeviceCategory.Other
        };
    }

    internal static (ushort Vid, ushort Pid) TryExtractUsbVidPid(string location)
    {
        if (string.IsNullOrWhiteSpace(location)) return (0, 0);

        // Matches HID paths ("VID_0B05&PID_19AF") and OpenRGB location strings ("HID: \\?\hid#vid_0b05&pid_19af...")
        var m = System.Text.RegularExpressions.Regex.Match(
            location,
            @"VID_([0-9A-Fa-f]{4}).*?PID_([0-9A-Fa-f]{4})",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        if (m.Success &&
            ushort.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out ushort vid) &&
            ushort.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.HexNumber, null, out ushort pid))
        {
            return (vid, pid);
        }

        return (0, 0);
    }

    private static string SanitizeIdPart(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "0";
        var sb = new StringBuilder(Math.Min(value.Length, 32));
        foreach (char ch in value)
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            if (sb.Length >= 28) break;
        }
        return sb.Length > 0 ? sb.ToString() : "0";
    }

    private static uint ReadUInt32(byte[] buf, ref int pos)
    {
        if (pos + 4 > buf.Length) throw new EndOfStreamException();
        uint val = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos, 4));
        pos += 4;
        return val;
    }

    private static int ReadInt32(byte[] buf, ref int pos)
    {
        if (pos + 4 > buf.Length) throw new EndOfStreamException();
        int val = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(pos, 4));
        pos += 4;
        return val;
    }

    private static ushort ReadUInt16(byte[] buf, ref int pos)
    {
        if (pos + 2 > buf.Length) throw new EndOfStreamException();
        ushort val = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(pos, 2));
        pos += 2;
        return val;
    }

    private static string ReadOpenRgbString(byte[] buf, ref int pos)
    {
        ushort len = ReadUInt16(buf, ref pos);
        if (len == 0) return string.Empty;
        if (pos + len > buf.Length) throw new EndOfStreamException();

        int actualLen = len;
        while (actualLen > 0 && buf[pos + actualLen - 1] == 0)
            actualLen--;

        string str = actualLen > 0 ? Encoding.UTF8.GetString(buf, pos, actualLen) : string.Empty;
        pos += len;
        return str;
    }

    private async Task SendPacketNoLockAsync(uint deviceIndex, uint packetId, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        if (_stream is null) throw new InvalidOperationException("Not connected");
        byte[] header = BuildPacketHeader(deviceIndex, packetId, (uint)payload.Length);
        await _stream.WriteAsync(header, ct).ConfigureAwait(false);
        if (!payload.IsEmpty)
            await _stream.WriteAsync(payload, ct).ConfigureAwait(false);
    }

    private async Task<byte[]> ReadExpectedReplyNoLockAsync(uint expectedPacketId, CancellationToken ct)
    {
        if (_stream is null) throw new InvalidOperationException("Not connected");

        var header = new byte[16];
        for (int attempt = 0; attempt < 32; attempt++)
        {
            await ReadExactlyAsync(_stream, header, ct).ConfigureAwait(false);
            if (header[0] != (byte)'O' || header[1] != (byte)'R' || header[2] != (byte)'G' || header[3] != (byte)'B')
                throw new InvalidDataException("Invalid OpenRGB packet magic");

            uint pktId = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8, 4));
            uint pktSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));
            if (pktSize > 8 * 1024 * 1024)
                throw new InvalidDataException($"OpenRGB packet too large: {pktSize}");

            var payload = pktSize > 0 ? new byte[pktSize] : Array.Empty<byte>();
            if (pktSize > 0)
                await ReadExactlyAsync(_stream, payload, ct).ConfigureAwait(false);

            if (pktId == expectedPacketId)
                return payload;

            // Unsolicited async server event (device list changed / detection status) — notify & keep reading!
            if (pktId == PacketDeviceListUpdated || pktId == PacketDetectionComplete)
            {
                DeviceListUpdatedByServer?.Invoke(this, EventArgs.Empty);
            }
        }

        throw new TimeoutException($"Did not receive expected OpenRGB reply {expectedPacketId}");
    }

    private static async Task ReadExactlyAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read <= 0)
                throw new EndOfStreamException("OpenRGB server closed connection");
            offset += read;
        }
    }

    private void DisconnectInternal()
    {
        try { _stream?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _stream = null;
        _tcp = null;
        ProtocolVersion = 0;
        ConnectedEndpoint = string.Empty;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisconnectInternal();
        _ioLock.Dispose();
    }
}
