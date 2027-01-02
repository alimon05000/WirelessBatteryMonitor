using WirelessBatteryMonitor.Localization;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using WirelessBatteryMonitor.Native;

namespace WirelessBatteryMonitor.Services.Audio;

public readonly record struct AudioLightMasterSnapshot(
    int MasterVolumePercent,
    bool IsMasterMuted,
    bool IsMicMuted,
    bool HasPlaybackDevice,
    bool HasCaptureDevice);

public sealed record AudioEndpointInfo(
    string Id,
    string Name,
    bool IsCapture,
    bool IsDefault,
    int VolumePercent,
    bool IsMuted,
    double PeakLevel,
    string IconGlyph);

public sealed record AudioAppSessionInfo(
    string SessionKey,
    uint ProcessId,
    bool IsSystemSounds,
    string DisplayName,
    string? ExecutablePath,
    int VolumePercent,
    bool IsMuted,
    bool IsActive,
    double PeakLevel);

public sealed record AudioCenterSnapshot(
    List<AudioEndpointInfo> PlaybackDevices,
    List<AudioEndpointInfo> CaptureDevices,
    List<AudioAppSessionInfo> AppSessions);

/// <summary>
/// Full native Windows Core Audio controller:
/// - Lists and switches default playback devices (headphones / speakers / monitor / Bluetooth)
/// - Lists and switches default microphones + gain + mute + live peak meter
/// - Lists and controls per-application volume &amp; mute + live per-app peak meters
/// </summary>
public sealed class AudioCenterService
{
    private sealed record CachedProcMeta(string ProcKey, string DisplayName, string? ExePath, long CachedAtMs);

    private readonly ConcurrentDictionary<string, BitmapSource?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<uint, CachedProcMeta> _procCache = new();

    /// <summary>
    /// Ultra-lightweight background check for the Taskbar audio pill (no session enumeration, no process lookups, no disk I/O).
    /// Safe to run on any background thread.
    /// </summary>
    public AudioLightMasterSnapshot CaptureLightMasterSnapshot()
    {
        int masterVol = 100;
        bool masterMuted = false;
        bool micMuted = false;
        bool hasOut = false;
        bool hasIn = false;

        CoreAudioNative.IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (CoreAudioNative.IMMDeviceEnumerator)new CoreAudioNative.MMDeviceEnumeratorComObject();

            if (enumerator.GetDefaultAudioEndpoint(CoreAudioNative.EDataFlow_eRender, CoreAudioNative.ERole_eConsole, out var outDev) == 0 && outDev is not null)
            {
                hasOut = true;
                try
                {
                    Guid iid = typeof(CoreAudioNative.IAudioEndpointVolume).GUID;
                    if (outDev.Activate(ref iid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var obj) == 0 && obj is CoreAudioNative.IAudioEndpointVolume vol)
                    {
                        try
                        {
                            if (vol.GetMasterVolumeLevelScalar(out float scalar) == 0)
                                masterVol = Math.Clamp((int)Math.Round(scalar * 100f), 0, 100);
                            vol.GetMute(out masterMuted);
                        }
                        finally { Marshal.ReleaseComObject(vol); }
                    }
                }
                finally { Marshal.ReleaseComObject(outDev); }
            }

            if (enumerator.GetDefaultAudioEndpoint(CoreAudioNative.EDataFlow_eCapture, CoreAudioNative.ERole_eConsole, out var inDev) == 0 && inDev is not null)
            {
                hasIn = true;
                try
                {
                    Guid iid = typeof(CoreAudioNative.IAudioEndpointVolume).GUID;
                    if (inDev.Activate(ref iid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var obj) == 0 && obj is CoreAudioNative.IAudioEndpointVolume vol)
                    {
                        try { vol.GetMute(out micMuted); }
                        finally { Marshal.ReleaseComObject(vol); }
                    }
                }
                finally { Marshal.ReleaseComObject(inDev); }
            }
        }
        catch { }
        finally
        {
            if (enumerator is not null)
                Marshal.ReleaseComObject(enumerator);
        }

        return new AudioLightMasterSnapshot(masterVol, masterMuted, micMuted, hasOut, hasIn);
    }

    public AudioCenterSnapshot CaptureSnapshot()
    {
        var playback = new List<AudioEndpointInfo>();
        var capture = new List<AudioEndpointInfo>();
        var sessions = new List<AudioAppSessionInfo>();

        CoreAudioNative.IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (CoreAudioNative.IMMDeviceEnumerator)new CoreAudioNative.MMDeviceEnumeratorComObject();

            string? defaultPlaybackId = GetDefaultEndpointId(enumerator, CoreAudioNative.EDataFlow_eRender);
            string? defaultCaptureId = GetDefaultEndpointId(enumerator, CoreAudioNative.EDataFlow_eCapture);

            EnumerateEndpoints(enumerator, CoreAudioNative.EDataFlow_eRender, defaultPlaybackId, isCapture: false, playback);
            EnumerateEndpoints(enumerator, CoreAudioNative.EDataFlow_eCapture, defaultCaptureId, isCapture: true, capture);

            EnumerateAppSessions(enumerator, sessions);
        }
        catch (Exception ex)
        {
            LogService.Warn($"Core Audio snapshot warning: {ex}");
        }
        finally
        {
            if (enumerator is not null)
                Marshal.ReleaseComObject(enumerator);
        }

        return new AudioCenterSnapshot(playback, capture, sessions);
    }

    public bool SetDefaultEndpoint(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;

        CoreAudioNative.IPolicyConfig? policy = null;
        try
        {
            policy = (CoreAudioNative.IPolicyConfig)new CoreAudioNative.PolicyConfigClientComObject();
            int hr0 = policy.SetDefaultEndpoint(deviceId, CoreAudioNative.ERole_eConsole);
            policy.SetDefaultEndpoint(deviceId, CoreAudioNative.ERole_eMultimedia);
            policy.SetDefaultEndpoint(deviceId, CoreAudioNative.ERole_eCommunications);
            return hr0 == 0;
        }
        catch (Exception ex)
        {
            LogService.Warn($"SetDefaultEndpoint failed ({deviceId}): {ex.Message}");
            return false;
        }
        finally
        {
            if (policy is not null)
                Marshal.ReleaseComObject(policy);
        }
    }

    public bool SetEndpointVolume(string deviceId, int percent)
    {
        float scalar = Math.Clamp(percent, 0, 100) / 100f;
        return WithEndpointVolume(deviceId, vol =>
        {
            var ctx = Guid.Empty;
            return vol.SetMasterVolumeLevelScalar(scalar, ref ctx) == 0;
        });
    }

    public bool SetEndpointMute(string deviceId, bool muted)
    {
        return WithEndpointVolume(deviceId, vol =>
        {
            var ctx = Guid.Empty;
            return vol.SetMute(muted, ref ctx) == 0;
        });
    }

    public bool AdjustDefaultPlaybackVolume(int deltaPercent)
    {
        CoreAudioNative.IMMDeviceEnumerator? enumerator = null;
        CoreAudioNative.IMMDevice? defDev = null;
        try
        {
            enumerator = (CoreAudioNative.IMMDeviceEnumerator)new CoreAudioNative.MMDeviceEnumeratorComObject();
            if (enumerator.GetDefaultAudioEndpoint(CoreAudioNative.EDataFlow_eRender, CoreAudioNative.ERole_eConsole, out defDev) != 0 || defDev is null)
                return false;

            Guid iid = typeof(CoreAudioNative.IAudioEndpointVolume).GUID;
            if (defDev.Activate(ref iid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj is not CoreAudioNative.IAudioEndpointVolume vol)
                return false;

            try
            {
                if (vol.GetMasterVolumeLevelScalar(out float cur) != 0)
                    return false;

                int nextPct = Math.Clamp((int)Math.Round(cur * 100f) + deltaPercent, 0, 100);
                var ctx = Guid.Empty;
                if (deltaPercent > 0 && vol.GetMute(out bool isMuted) == 0 && isMuted)
                    vol.SetMute(false, ref ctx);

                return vol.SetMasterVolumeLevelScalar(nextPct / 100f, ref ctx) == 0;
            }
            finally
            {
                Marshal.ReleaseComObject(vol);
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            if (defDev is not null) Marshal.ReleaseComObject(defDev);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    public bool SetAppSessionVolume(string sessionKey, int percent)
    {
        float scalar = Math.Clamp(percent, 0, 100) / 100f;
        return ModifyMatchingSessions(sessionKey, vol =>
        {
            var ctx = Guid.Empty;
            vol.SetMasterVolume(scalar, ref ctx);
        });
    }

    public bool SetAppSessionMute(string sessionKey, bool muted)
    {
        return ModifyMatchingSessions(sessionKey, vol =>
        {
            var ctx = Guid.Empty;
            vol.SetMute(muted, ref ctx);
        });
    }

    public BitmapSource? GetAppIcon(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return null;

        if (_iconCache.TryGetValue(exePath, out var cached))
            return cached;

        BitmapSource? result = null;
        try
        {
            if (File.Exists(exePath))
            {
                using var ico = Icon.ExtractAssociatedIcon(exePath);
                if (ico is not null)
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(
                        ico.Handle,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(32, 32));
                    src.Freeze();
                    result = src;
                }
            }
        }
        catch
        {
            result = null;
        }

        _iconCache[exePath] = result;
        return result;
    }

    private static bool WithEndpointVolume(string deviceId, Func<CoreAudioNative.IAudioEndpointVolume, bool> action)
    {
        CoreAudioNative.IMMDeviceEnumerator? enumerator = null;
        CoreAudioNative.IMMDevice? dev = null;
        try
        {
            enumerator = (CoreAudioNative.IMMDeviceEnumerator)new CoreAudioNative.MMDeviceEnumeratorComObject();
            if (enumerator.GetDevice(deviceId, out dev) != 0 || dev is null)
                return false;

            Guid iid = typeof(CoreAudioNative.IAudioEndpointVolume).GUID;
            if (dev.Activate(ref iid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj is not CoreAudioNative.IAudioEndpointVolume vol)
                return false;

            try
            {
                return action(vol);
            }
            finally
            {
                Marshal.ReleaseComObject(vol);
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            if (dev is not null) Marshal.ReleaseComObject(dev);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private static bool ModifyMatchingSessions(string sessionKey, Action<CoreAudioNative.ISimpleAudioVolume> mutator)
    {
        CoreAudioNative.IMMDeviceEnumerator? enumerator = null;
        CoreAudioNative.IMMDevice? defOut = null;
        CoreAudioNative.IAudioSessionManager2? mgr = null;
        CoreAudioNative.IAudioSessionEnumerator? se = null;

        try
        {
            enumerator = (CoreAudioNative.IMMDeviceEnumerator)new CoreAudioNative.MMDeviceEnumeratorComObject();
            if (enumerator.GetDefaultAudioEndpoint(CoreAudioNative.EDataFlow_eRender, CoreAudioNative.ERole_eConsole, out defOut) != 0 || defOut is null)
                return false;

            Guid smIid = typeof(CoreAudioNative.IAudioSessionManager2).GUID;
            if (defOut.Activate(ref smIid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var smObj) != 0 || smObj is not CoreAudioNative.IAudioSessionManager2 m)
                return false;
            mgr = m;

            if (mgr.GetSessionEnumerator(out se) != 0 || se is null)
                return false;

            se.GetCount(out int count);
            bool any = false;

            for (int i = 0; i < count; i++)
            {
                if (se.GetSession(i, out var rawSession) != 0 || rawSession is null)
                    continue;

                try
                {
                    if (rawSession is not CoreAudioNative.IAudioSessionControl2 session)
                        continue;

                    string key = ComputeSessionKey(session, out _, out _, out _, out _);
                    if (string.Equals(key, sessionKey, StringComparison.OrdinalIgnoreCase) &&
                        rawSession is CoreAudioNative.ISimpleAudioVolume vol)
                    {
                        mutator(vol);
                        any = true;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(rawSession);
                }
            }

            return any;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (se is not null) Marshal.ReleaseComObject(se);
            if (mgr is not null) Marshal.ReleaseComObject(mgr);
            if (defOut is not null) Marshal.ReleaseComObject(defOut);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private static string? GetDefaultEndpointId(CoreAudioNative.IMMDeviceEnumerator enumerator, int dataFlow)
    {
        if (enumerator.GetDefaultAudioEndpoint(dataFlow, CoreAudioNative.ERole_eConsole, out var dev) != 0 || dev is null)
            return null;

        try
        {
            dev.GetId(out string id);
            return id;
        }
        finally
        {
            Marshal.ReleaseComObject(dev);
        }
    }

    private static void EnumerateEndpoints(
        CoreAudioNative.IMMDeviceEnumerator enumerator,
        int dataFlow,
        string? defaultId,
        bool isCapture,
        List<AudioEndpointInfo> target)
    {
        if (enumerator.EnumAudioEndpoints(dataFlow, CoreAudioNative.DEVICE_STATE_ACTIVE, out var col) != 0 || col is null)
            return;

        try
        {
            col.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (col.Item(i, out var dev) != 0 || dev is null)
                    continue;

                try
                {
                    dev.GetId(out string id);
                    string name = CoreAudioNative.ReadStringProperty(dev, CoreAudioNative.PKEY_Device_FriendlyName)
                                  ?? CoreAudioNative.ReadStringProperty(dev, CoreAudioNative.PKEY_Device_DeviceDesc)
                                  ?? (isCapture ? UiText.Get("Микрофон") : UiText.Get("Аудиовыход"));

                    uint? formFactor = CoreAudioNative.ReadUInt32Property(dev, CoreAudioNative.PKEY_AudioEndpoint_FormFactor);

                    int volPct = 100;
                    bool muted = false;
                    Guid volIid = typeof(CoreAudioNative.IAudioEndpointVolume).GUID;
                    if (dev.Activate(ref volIid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var volObj) == 0 && volObj is CoreAudioNative.IAudioEndpointVolume vol)
                    {
                        try
                        {
                            if (vol.GetMasterVolumeLevelScalar(out float scalar) == 0)
                                volPct = Math.Clamp((int)Math.Round(scalar * 100f), 0, 100);
                            vol.GetMute(out muted);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(vol);
                        }
                    }

                    double peak = 0;
                    Guid meterIid = typeof(CoreAudioNative.IAudioMeterInformation).GUID;
                    if (dev.Activate(ref meterIid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var meterObj) == 0 && meterObj is CoreAudioNative.IAudioMeterInformation meter)
                    {
                        try
                        {
                            if (meter.GetPeakValue(out float p) == 0)
                                peak = Math.Clamp(p, 0f, 1f);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(meter);
                        }
                    }

                    target.Add(new AudioEndpointInfo(
                        id,
                        name,
                        isCapture,
                        string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase),
                        volPct,
                        muted,
                        peak,
                        PickEndpointGlyph(isCapture, formFactor, name)));
                }
                finally
                {
                    Marshal.ReleaseComObject(dev);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(col);
        }

        // Default device first, then alphabetical
        target.Sort((a, b) =>
        {
            int d = b.IsDefault.CompareTo(a.IsDefault);
            return d != 0 ? d : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        });
    }

    private static void EnumerateAppSessions(CoreAudioNative.IMMDeviceEnumerator enumerator, List<AudioAppSessionInfo> target)
    {
        if (enumerator.GetDefaultAudioEndpoint(CoreAudioNative.EDataFlow_eRender, CoreAudioNative.ERole_eConsole, out var defOut) != 0 || defOut is null)
            return;

        CoreAudioNative.IAudioSessionManager2? mgr = null;
        CoreAudioNative.IAudioSessionEnumerator? se = null;
        try
        {
            Guid smIid = typeof(CoreAudioNative.IAudioSessionManager2).GUID;
            if (defOut.Activate(ref smIid, CoreAudioNative.CLSCTX_ALL, IntPtr.Zero, out var smObj) != 0 || smObj is not CoreAudioNative.IAudioSessionManager2 m)
                return;
            mgr = m;

            if (mgr.GetSessionEnumerator(out se) != 0 || se is null)
                return;

            se.GetCount(out int count);
            var grouped = new Dictionary<string, AudioAppSessionInfo>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < count; i++)
            {
                if (se.GetSession(i, out var rawSession) != 0 || rawSession is null)
                    continue;

                try
                {
                    if (rawSession is not CoreAudioNative.IAudioSessionControl2 session)
                        continue;

                    session.GetState(out int state);
                    if (state == CoreAudioNative.AudioSessionStateExpired)
                        continue;

                    string key = ComputeSessionKey(session, out uint pid, out bool isSystem, out string displayName, out string? exePath);

                    int volPct = 100;
                    bool muted = false;
                    if (rawSession is CoreAudioNative.ISimpleAudioVolume vol)
                    {
                        if (vol.GetMasterVolume(out float scalar) == 0)
                            volPct = Math.Clamp((int)Math.Round(scalar * 100f), 0, 100);
                        vol.GetMute(out muted);
                    }

                    double peak = 0;
                    if (rawSession is CoreAudioNative.IAudioMeterInformation meter && meter.GetPeakValue(out float p) == 0)
                    {
                        peak = Math.Clamp(p, 0f, 1f);
                    }

                    bool isActive = state == CoreAudioNative.AudioSessionStateActive;

                    if (grouped.TryGetValue(key, out var existing))
                    {
                        grouped[key] = existing with
                        {
                            IsActive = existing.IsActive || isActive,
                            PeakLevel = Math.Max(existing.PeakLevel, peak),
                            ExecutablePath = existing.ExecutablePath ?? exePath
                        };
                    }
                    else
                    {
                        grouped[key] = new AudioAppSessionInfo(
                            key,
                            pid,
                            isSystem,
                            displayName,
                            exePath,
                            volPct,
                            muted,
                            isActive,
                            peak);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(rawSession);
                }
            }

            target.AddRange(grouped.Values
                .OrderBy(s => s.IsSystemSounds) // User apps first, System Sounds last
                .ThenByDescending(s => s.IsActive)
                .ThenBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase));
        }
        finally
        {
            if (se is not null) Marshal.ReleaseComObject(se);
            if (mgr is not null) Marshal.ReleaseComObject(mgr);
            Marshal.ReleaseComObject(defOut);
        }
    }

    private static string ComputeSessionKey(
        CoreAudioNative.IAudioSessionControl2 session,
        out uint pid,
        out bool isSystemSounds,
        out string fallbackName,
        out string? exePath)
    {
        isSystemSounds = session.IsSystemSoundsSession() == 0;
        session.GetProcessId(out pid);
        session.GetDisplayName(out string rawDisplay);
        exePath = null;

        if (isSystemSounds || pid == 0)
        {
            isSystemSounds = true;
            fallbackName = UiText.Get("Системные звуки");
            return "sys:sounds";
        }

        long now = Environment.TickCount64;
        if (_procCache.TryGetValue(pid, out var cached) && now - cached.CachedAtMs < 30_000)
        {
            fallbackName = cached.DisplayName;
            exePath = cached.ExePath;
            return cached.ProcKey;
        }

        // Prevent unbounded cache growth across long sessions
        if (_procCache.Count > 128)
            _procCache.Clear();

        string procKey = $"pid:{pid}";
        fallbackName = !string.IsNullOrWhiteSpace(rawDisplay) && !rawDisplay.StartsWith('@')
            ? rawDisplay.Trim()
            : UiText.Format("Приложение ({0})", pid);

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            string procName = proc.ProcessName;
            if (!string.IsNullOrWhiteSpace(procName))
            {
                procKey = $"app:{procName.ToLowerInvariant()}";
                if (string.IsNullOrWhiteSpace(rawDisplay) || rawDisplay.StartsWith('@'))
                    fallbackName = FriendlyProcessName(procName);
            }

            try
            {
                exePath = proc.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    var vi = FileVersionInfo.GetVersionInfo(exePath);
                    if (!string.IsNullOrWhiteSpace(vi.FileDescription))
                        fallbackName = vi.FileDescription.Trim();
                    else if (!string.IsNullOrWhiteSpace(vi.ProductName))
                        fallbackName = vi.ProductName.Trim();
                }
            }
            catch
            {
                if (!string.IsNullOrWhiteSpace(procName))
                    fallbackName = FriendlyProcessName(procName);
            }
        }
        catch { }

        _procCache[pid] = new CachedProcMeta(procKey, fallbackName, exePath, now);
        return procKey;
    }

    private static string FriendlyProcessName(string raw) => raw.ToLowerInvariant() switch
    {
        "chrome" => "Google Chrome",
        "msedge" => "Microsoft Edge",
        "firefox" => "Mozilla Firefox",
        "opera" => "Opera",
        "brave" => "Brave",
        "yandex" => UiText.Get("Яндекс Браузер"),
        "discord" => "Discord",
        "telegram" => "Telegram",
        "spotify" => "Spotify",
        "steam" => "Steam",
        "vlc" => "VLC Media Player",
        "obs64" => "OBS Studio",
        _ => raw.Length > 1 ? char.ToUpper(raw[0]) + raw[1..] : raw
    };

    private static string PickEndpointGlyph(bool isCapture, uint? formFactor, string name)
    {
        if (isCapture)
            return "\uE720"; // Microphone

        var n = name.ToLowerInvariant();
        if (formFactor is 3 or 5 || n.Contains("headphone") || n.Contains("headset") || n.Contains("earbud") || n.Contains("наушник") || n.Contains("гарнитур") || n.Contains("2nd output"))
            return "\uE7F6"; // Headphone

        if (formFactor is 4 or 9 || n.Contains("nvidia") || n.Contains("amd high def") || n.Contains("hdmi") || n.Contains("display") || n.Contains("monitor"))
            return "\uE7F4"; // TVMonitor

        return "\uE7F5"; // Speakers
    }
}
