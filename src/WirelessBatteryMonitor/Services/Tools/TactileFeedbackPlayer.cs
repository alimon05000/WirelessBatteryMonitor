using System.IO;
using System.Media;

namespace WirelessBatteryMonitor.Services.Tools;

/// <summary>
/// Ultra-lightweight synthesized Force-Touch style micro-tactile audio clicks (pure in-memory 44.1 kHz PCM WAV,
/// ~1.2 KB each, zero external audio assets, strictly rate-limited and non-blocking).
/// </summary>
public static class TactileFeedbackPlayer
{
    private static readonly byte[] TapWav = SynthesizeHapticWav(baseFreqHz: 215, accentFreqHz: 1080, durationMs: 11, amplitude: 0.13);
    private static readonly byte[] SwitchWav = SynthesizeHapticWav(baseFreqHz: 340, accentFreqHz: 1450, durationMs: 13, amplitude: 0.11);

    private static long _lastPlayTickMs;

    public static bool Enabled { get; set; } = true;

    public static void PlayTap() => PlayInternal(TapWav);

    public static void PlaySwitch() => PlayInternal(SwitchWav);

    private static void PlayInternal(byte[] wav)
    {
        if (!Enabled) return;

        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref _lastPlayTickMs);
        if (now - prev < 55) return;
        if (Interlocked.CompareExchange(ref _lastPlayTickMs, now, prev) != prev) return;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                using var ms = new MemoryStream(wav, writable: false);
                using var player = new SoundPlayer(ms);
                player.Play();
            }
            catch
            {
                // Audio device absent or muted; fail silently.
            }
        });
    }

    /// <summary>
    /// Generates a crisp, whisper-soft MacBook Force-Touch style damped impulse WAV in memory.
    /// Public for unit testing.
    /// </summary>
    public static byte[] SynthesizeHapticWav(double baseFreqHz, double accentFreqHz, int durationMs, double amplitude)
    {
        const int sampleRate = 44100;
        int samples = Math.Max(64, sampleRate * durationMs / 1000);
        int dataBytes = samples * 2;

        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);

        // Standard RIFF/WAVE PCM 16-bit mono header
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);       // PCM
        bw.Write((short)1);       // Mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2); // ByteRate
        bw.Write((short)2);       // BlockAlign
        bw.Write((short)16);      // BitsPerSample
        bw.Write("data"u8);
        bw.Write(dataBytes);

        for (int i = 0; i < samples; i++)
        {
            double t = (double)i / sampleRate;
            double progress = (double)i / samples;
            // Fast smooth attack (first 0.8ms) + exponential decay (like physical haptic actuator)
            double attack = Math.Min(1.0, i / (sampleRate * 0.0008));
            double env = attack * Math.Exp(-progress * 6.5);
            double body = Math.Sin(2.0 * Math.PI * baseFreqHz * t);
            double crisp = 0.35 * Math.Sin(2.0 * Math.PI * accentFreqHz * t) * Math.Exp(-progress * 11.0);
            double val = Math.Clamp((body + crisp) * env * amplitude, -1.0, 1.0);
            bw.Write((short)(val * short.MaxValue));
        }

        return ms.ToArray();
    }
}
