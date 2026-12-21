using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.PcRgb;
using Xunit;

namespace WirelessBatteryMonitor.Tests;

public sealed class PcRgbTests
{
    [Fact]
    public void PcRgbColor_HexHsvAndOpenRgbWireFormat_RoundTripAccurately()
    {
        var c = PcRgbColor.FromHex("#38BDF8", PcRgbColor.Black);
        Assert.Equal((byte)0x38, c.R);
        Assert.Equal((byte)0xBD, c.G);
        Assert.Equal((byte)0xF8, c.B);
        Assert.Equal("#38BDF8", c.ToHex());

        // OpenRGB wire format is 0x00BBGGRR
        uint wire = c.ToOpenRgbUint32();
        Assert.Equal(0x00F8BD38u, wire);
        Assert.Equal(c, PcRgbColor.FromOpenRgbUint32(wire));

        // 3-digit shorthand and alpha prefix
        Assert.Equal(new PcRgbColor(255, 0, 170), PcRgbColor.FromHex("#F0A", PcRgbColor.Black));
        Assert.Equal(new PcRgbColor(16, 32, 48), PcRgbColor.FromHex("#FF102030", PcRgbColor.Black));

        // HSV roundtrip
        c.ToHsv(out double h, out double s, out double v);
        var back = PcRgbColor.FromHsv(h, s, v);
        Assert.InRange(Math.Abs(back.R - c.R), 0, 1);
        Assert.InRange(Math.Abs(back.G - c.G), 0, 1);
        Assert.InRange(Math.Abs(back.B - c.B), 0, 1);
    }

    [Fact]
    public void OpenRgbSdkClient_BinaryBuildersAndProtocolV4Parser_MatchOfficialSpec()
    {
        // Header check
        byte[] hdr = OpenRgbSdkClient.BuildPacketHeader(2, OpenRgbSdkClient.PacketUpdateLeds, 26);
        Assert.Equal("ORGB", Encoding.ASCII.GetString(hdr, 0, 4));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(4, 4)));
        Assert.Equal(OpenRgbSdkClient.PacketUpdateLeds, BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(8, 4)));
        Assert.Equal(26u, BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(12, 4)));

        // UpdateLEDs payload check
        PcRgbColor[] leds = [new(255, 0, 0), new(0, 255, 0), new(0, 0, 255)];
        byte[] upd = OpenRgbSdkClient.BuildUpdateLedsPayload(leds);
        Assert.Equal((uint)upd.Length, BinaryPrimitives.ReadUInt32LittleEndian(upd.AsSpan(0, 4)));
        Assert.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(upd.AsSpan(4, 2)));
        Assert.Equal(0x000000FFu, BinaryPrimitives.ReadUInt32LittleEndian(upd.AsSpan(6, 4)));
        Assert.Equal(0x0000FF00u, BinaryPrimitives.ReadUInt32LittleEndian(upd.AsSpan(10, 4)));
        Assert.Equal(0x00FF0000u, BinaryPrimitives.ReadUInt32LittleEndian(upd.AsSpan(14, 4)));

        // ResizeZone payload check
        byte[] rsz = OpenRgbSdkClient.BuildResizeZonePayload(1, 24);
        Assert.Equal(8, rsz.Length);
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(rsz.AsSpan(0, 4)));
        Assert.Equal(24, BinaryPrimitives.ReadInt32LittleEndian(rsz.AsSpan(4, 4)));

        // Full synthetic OpenRGB v4 controller payload parsing
        byte[] ctrlData = BuildSyntheticOpenRgbControllerV4(
            name: "ASUS ROG STRIX B650E",
            vendor: "ASUS",
            location: @"HID: \\?\hid#vid_0b05&pid_19af#7&123",
            argbFanLedCount: 18);

        var parsed = OpenRgbSdkClient.ParseControllerData(ctrlData, protocolVersion: 4, controllerIndex: 0);
        Assert.NotNull(parsed);
        Assert.Equal("ASUS ROG STRIX B650E", parsed!.Name);
        Assert.Equal("ASUS", parsed.Vendor);
        Assert.Equal(PcRgbDeviceCategory.Motherboard, parsed.Category);
        Assert.Equal((ushort)0x0B05, parsed.UsbVendorId);
        Assert.Equal((ushort)0x19AF, parsed.UsbProductId);
        Assert.True(parsed.SupportsDirectMode);
        Assert.True(parsed.SupportsHardwareModes);
        Assert.True(parsed.SupportsSaveToFlash);
        Assert.Equal(2, parsed.HardwareModes.Count);
        Assert.Equal("Direct", parsed.HardwareModes[0].Name);
        Assert.Equal("Rainbow", parsed.HardwareModes[1].Name);
        Assert.Equal(2, parsed.Zones.Count);
        Assert.True(parsed.Zones[1].IsResizable);
        Assert.Equal(18, parsed.Zones[1].LedCount);
        Assert.Equal(22, parsed.LedCount);

        // UpdateMode payload size consistency
        byte[] modePkt = OpenRgbSdkClient.BuildUpdateModePayload(parsed.HardwareModes[1], protocolVersion: 4);
        Assert.Equal((uint)modePkt.Length, BinaryPrimitives.ReadUInt32LittleEndian(modePkt.AsSpan(0, 4)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(modePkt.AsSpan(4, 4)));
    }

    [Fact]
    public async Task OpenRgbSdkClient_ConnectsAndTalksToLoopbackMockServer()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        bool receivedResize = false;
        bool receivedLeds = false;
        int lastResizedSize = 0;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var hdr = new byte[16];

            while (true)
            {
                int r = await ReadExactOrZeroAsync(stream, hdr);
                if (r < 16) break;

                uint devIdx = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(4, 4));
                uint pktId = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(8, 4));
                uint pktSize = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(12, 4));
                byte[] body = pktSize > 0 ? new byte[pktSize] : Array.Empty<byte>();
                if (pktSize > 0 && await ReadExactOrZeroAsync(stream, body) < pktSize) break;

                if (pktId == OpenRgbSdkClient.PacketRequestProtocolVersion)
                {
                    byte[] reply = new byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(reply, 6u); // Simulate OpenRGB 1.1 server
                    await WritePacketAsync(stream, 0, pktId, reply);
                }
                else if (pktId == OpenRgbSdkClient.PacketRequestControllerCount)
                {
                    // Push an unsolicited DEVICE_LIST_UPDATED before the real reply to test resilience!
                    await WritePacketAsync(stream, 0, OpenRgbSdkClient.PacketDeviceListUpdated, Array.Empty<byte>());
                    byte[] reply = new byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(reply, 1u);
                    await WritePacketAsync(stream, 0, pktId, reply);
                }
                else if (pktId == OpenRgbSdkClient.PacketRequestControllerData)
                {
                    byte[] ctrl = BuildSyntheticOpenRgbControllerV4("MSI ARGB Fan Hub", "MSI", "HID: VID_1462&PID_7C91", 12);
                    await WritePacketAsync(stream, devIdx, pktId, ctrl);
                }
                else if (pktId == OpenRgbSdkClient.PacketResizeZone)
                {
                    receivedResize = true;
                    lastResizedSize = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4, 4));
                }
                else if (pktId == OpenRgbSdkClient.PacketUpdateLeds)
                {
                    receivedLeds = true;
                    break;
                }
            }
        });

        try
        {
            using var sdk = new OpenRgbSdkClient();
            bool connected = await sdk.ConnectAsync("127.0.0.1", port);
            Assert.True(connected);
            Assert.Equal(4u, sdk.ProtocolVersion); // Clamped cleanly to v4!

            var controllers = await sdk.GetAllControllersAsync();
            Assert.Single(controllers);
            Assert.Equal("MSI ARGB Fan Hub", controllers[0].Name);

            Assert.True(await sdk.SetCustomModeAsync(0));
            Assert.True(await sdk.ResizeZoneAsync(0, 1, 24));
            Assert.True(await sdk.UpdateLedsAsync(0, new[] { PcRgbColor.Cyan, PcRgbColor.Magenta }));

            await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(receivedResize);
            Assert.Equal(24, lastResizedSize);
            Assert.True(receivedLeds);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void PcRgbEffectsEngine_AllTwelveModesRenderValidDeterministicFrames()
    {
        var telemetry = new PcRgbTelemetrySample(
            AudioPeak: 0.78,
            CpuThermalNormalized: 0.85,
            CpuTemperatureCelsius: 78,
            ScreenDominantColor: new PcRgbColor(40, 180, 240),
            ScreenLeftColor: new PcRgbColor(255, 60, 80),
            ScreenRightColor: new PcRgbColor(80, 255, 120));

        var buffer = new PcRgbColor[24];

        foreach (PcRgbEffectType effect in Enum.GetValues<PcRgbEffectType>())
        {
            var cfg = new PcRgbEffectConfig
            {
                Effect = effect,
                PrimaryColorHex = "#00F0FF",
                SecondaryColorHex = "#FF1CF7",
                Brightness = 100,
                Speed = 60
            };

            PcRgbEffectsEngine.RenderFrame(cfg, timeSeconds: 1.5, telemetry, buffer);

            if (effect == PcRgbEffectType.Off)
            {
                Assert.All(buffer, c => Assert.Equal(PcRgbColor.Black, c));
                Assert.False(PcRgbEffectsEngine.RequiresAnimationLoop(cfg));
            }
            else if (effect == PcRgbEffectType.Static)
            {
                Assert.All(buffer, c => Assert.Equal(PcRgbColor.Cyan, c));
                Assert.False(PcRgbEffectsEngine.RequiresAnimationLoop(cfg));
            }
            else
            {
                Assert.True(buffer.Any(c => c.R > 0 || c.G > 0 || c.B > 0), $"Effect {effect} should produce visible output.");
                Assert.True(PcRgbEffectsEngine.RequiresAnimationLoop(cfg));
            }
        }

        // Brightness 0 always turns off LEDs regardless of mode
        var darkCfg = new PcRgbEffectConfig { Effect = PcRgbEffectType.RainbowWave, Brightness = 0 };
        PcRgbEffectsEngine.RenderFrame(darkCfg, 2.0, telemetry, buffer);
        Assert.All(buffer, c => Assert.Equal(PcRgbColor.Black, c));
    }

    [Fact]
    public void SettingsService_PersistsPcRgbMasterConfigPresetsAndOverridesAcrossReload()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "wbm_pcrgb_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string settingsPath = Path.Combine(tempDir, "settings.json");
            var svc1 = new SettingsService(settingsPath);
            svc1.Update(s =>
            {
                s.PcRgb.Enabled = true;
                s.PcRgb.TargetFps = 45;
                s.PcRgb.MasterConfig.Effect = PcRgbEffectType.Comet;
                s.PcRgb.MasterConfig.PrimaryColorHex = "#FF6B00";
                s.PcRgb.MasterConfig.SecondaryColorHex = "#FFD000";
                s.PcRgb.MasterConfig.Brightness = 80;
                s.PcRgb.CustomPresets.Add(new PcRgbPreset
                {
                    Id = "test-p1",
                    Name = "Игровой вечер",
                    Config = new PcRgbEffectConfig { Effect = PcRgbEffectType.AudioPulse, PrimaryColorHex = "#A855F7" }
                });
                s.PcRgb.DeviceOverrides["openrgb:0:MB"] = new PcRgbDeviceOverride
                {
                    DeviceId = "openrgb:0:MB",
                    SyncWithMaster = false,
                    IsEnabled = true,
                    CustomConfig = new PcRgbEffectConfig { Effect = PcRgbEffectType.Static, PrimaryColorHex = "#00E676" }
                };
            });

            var svc2 = new SettingsService(settingsPath);
            Assert.Equal(45, svc2.Current.PcRgb.TargetFps);
            Assert.Equal(PcRgbEffectType.Comet, svc2.Current.PcRgb.MasterConfig.Effect);
            Assert.Equal("#FF6B00", svc2.Current.PcRgb.MasterConfig.PrimaryColorHex);
            Assert.Single(svc2.Current.PcRgb.CustomPresets);
            Assert.Equal("Игровой вечер", svc2.Current.PcRgb.CustomPresets[0].Name);
            Assert.True(svc2.Current.PcRgb.DeviceOverrides.TryGetValue("openrgb:0:MB", out var ov));
            Assert.False(ov!.SyncWithMaster);
            Assert.Equal("#00E676", ov.CustomConfig.PrimaryColorHex);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static byte[] BuildSyntheticOpenRgbControllerV4(string name, string vendor, string location, int argbFanLedCount)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        bw.Write(0u); // placeholder for data_size
        bw.Write(0); // DEVICE_TYPE_MOTHERBOARD
        WriteOpenRgbStr(bw, name);
        WriteOpenRgbStr(bw, vendor);
        WriteOpenRgbStr(bw, "Aura USB Controller");
        WriteOpenRgbStr(bw, "2.0");
        WriteOpenRgbStr(bw, "SN12345");
        WriteOpenRgbStr(bw, location);

        // 2 modes: Direct + Rainbow (with manual save)
        bw.Write((ushort)2);
        bw.Write(0); // active_mode = 0

        // Mode 0: Direct
        WriteOpenRgbStr(bw, "Direct");
        bw.Write(0); // value
        bw.Write(PcRgbHardwareModeInfo.FlagHasPerLedColor);
        bw.Write(0u); bw.Write(0u); // speed min/max
        bw.Write(0u); bw.Write(100u); // brightness min/max (v3+)
        bw.Write(0u); bw.Write(0u); // colors min/max
        bw.Write(0u); // speed
        bw.Write(100u); // brightness
        bw.Write(0u); // direction
        bw.Write(1u); // MODE_COLORS_PER_LED
        bw.Write((ushort)0); // num colors

        // Mode 1: Rainbow (saveable)
        WriteOpenRgbStr(bw, "Rainbow");
        bw.Write(1);
        bw.Write(PcRgbHardwareModeInfo.FlagHasSpeed | PcRgbHardwareModeInfo.FlagHasBrightness | PcRgbHardwareModeInfo.FlagManualSave);
        bw.Write(0u); bw.Write(10u);
        bw.Write(0u); bw.Write(100u);
        bw.Write(0u); bw.Write(1u);
        bw.Write(5u);
        bw.Write(100u);
        bw.Write(0u);
        bw.Write(2u);
        bw.Write((ushort)1);
        bw.Write(PcRgbColor.Cyan.ToOpenRgbUint32());

        // 2 zones: Mainboard (4 fixed LEDs) + ARGB Header 1 (resizable 0..120, currently argbFanLedCount)
        bw.Write((ushort)2);

        // Zone 0
        WriteOpenRgbStr(bw, "Mainboard");
        bw.Write(1); // Linear
        bw.Write(4u); bw.Write(4u); bw.Write(4u);
        bw.Write((ushort)0); // matrix_map_size
        bw.Write((ushort)0); // segments (v4)

        // Zone 1 (resizable ARGB fan header with 1 segment)
        WriteOpenRgbStr(bw, "Addressable 1 (Fans)");
        bw.Write(1);
        bw.Write(0u); bw.Write(120u); bw.Write((uint)argbFanLedCount);
        bw.Write((ushort)0);
        bw.Write((ushort)1); // 1 segment
        WriteOpenRgbStr(bw, "Front Fans");
        bw.Write(1); bw.Write(0u); bw.Write((uint)argbFanLedCount);

        int totalLeds = 4 + argbFanLedCount;
        bw.Write((ushort)totalLeds);
        for (int i = 0; i < totalLeds; i++)
        {
            WriteOpenRgbStr(bw, $"LED {i + 1}");
            bw.Write((uint)i);
        }

        bw.Write((ushort)totalLeds);
        for (int i = 0; i < totalLeds; i++)
            bw.Write(PcRgbColor.Cyan.ToOpenRgbUint32());

        byte[] data = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0, 4), (uint)data.Length);
        return data;
    }

    private static void WriteOpenRgbStr(BinaryWriter bw, string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s + "\0");
        bw.Write((ushort)b.Length);
        bw.Write(b);
    }

    private static async Task WritePacketAsync(NetworkStream stream, uint devIdx, uint pktId, byte[] body)
    {
        byte[] hdr = OpenRgbSdkClient.BuildPacketHeader(devIdx, pktId, (uint)body.Length);
        await stream.WriteAsync(hdr);
        if (body.Length > 0)
            await stream.WriteAsync(body);
    }

    private static async Task<int> ReadExactOrZeroAsync(NetworkStream stream, byte[] buf)
    {
        int offset = 0;
        while (offset < buf.Length)
        {
            int n = await stream.ReadAsync(buf.AsMemory(offset, buf.Length - offset));
            if (n <= 0) return offset;
            offset += n;
        }
        return offset;
    }
}
