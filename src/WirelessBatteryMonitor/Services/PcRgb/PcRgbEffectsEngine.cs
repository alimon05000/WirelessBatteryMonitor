using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.PcRgb;

/// <summary>
/// Pure, deterministic, allocation-free 12-mode RGB frame renderer for PC fans, ARGB strips,
/// motherboards, RAM, GPUs, and Windows 11 Dynamic Lighting arrays.
/// </summary>
public static class PcRgbEffectsEngine
{
    public static void RenderFrame(
        PcRgbEffectConfig config,
        double timeSeconds,
        PcRgbTelemetrySample telemetry,
        Span<PcRgbColor> destination)
    {
        int count = destination.Length;
        if (count == 0) return;

        double brightness = Math.Clamp(config.Brightness / 100.0, 0.0, 1.0);
        if (config.Effect == PcRgbEffectType.Off || brightness <= 0.001)
        {
            destination.Fill(PcRgbColor.Black);
            return;
        }

        var primary = config.PrimaryColor;
        var secondary = config.SecondaryColor;
        double speedFactor = 0.25 + (Math.Clamp(config.Speed, 1, 100) / 100.0) * 2.75; // 0.25x .. 3.0x
        double dir = config.DirectionReversed ? -1.0 : 1.0;

        switch (config.Effect)
        {
            case PcRgbEffectType.Static:
            {
                var c = primary.ScaleBrightness(brightness);
                destination.Fill(c);
                break;
            }

            case PcRgbEffectType.Breathing:
            {
                double phase = timeSeconds * speedFactor * 1.45;
                double wave = 0.5 - 0.5 * Math.Cos(phase);
                bool dualColor = primary != secondary;
                PcRgbColor baseColor = dualColor
                    ? PcRgbColor.Lerp(primary, secondary, 0.5 - 0.5 * Math.Cos(phase * 0.5))
                    : primary;

                double pulse = 0.10 + 0.90 * Math.Pow(wave, 1.35);
                var c = baseColor.ScaleBrightness(brightness * pulse);
                destination.Fill(c);
                break;
            }

            case PcRgbEffectType.RainbowWave:
            {
                double baseHue = (timeSeconds * speedFactor * 72.0 * dir) % 360.0;
                for (int i = 0; i < count; i++)
                {
                    double frac = count > 1 ? (double)i / count : 0.0;
                    double hue = (baseHue + frac * 360.0) % 360.0;
                    destination[i] = PcRgbColor.FromHsv(hue, 1.0, brightness);
                }
                break;
            }

            case PcRgbEffectType.SpectrumCycle:
            {
                double hue = (timeSeconds * speedFactor * 48.0) % 360.0;
                var c = PcRgbColor.FromHsv(hue, 1.0, brightness);
                destination.Fill(c);
                break;
            }

            case PcRgbEffectType.GradientFlow:
            {
                double phase = timeSeconds * speedFactor * 1.7 * dir;
                for (int i = 0; i < count; i++)
                {
                    double frac = count > 1 ? (double)i / count : 0.0;
                    double t = 0.5 + 0.5 * Math.Sin((frac * Math.PI * 2.0) + phase);
                    destination[i] = PcRgbColor.Lerp(primary, secondary, t).ScaleBrightness(brightness);
                }
                break;
            }

            case PcRgbEffectType.Comet:
            {
                double headPos = (((timeSeconds * speedFactor * 0.65 * dir) % 1.0) + 1.0) % 1.0;
                for (int i = 0; i < count; i++)
                {
                    double frac = count > 1 ? (double)i / count : 0.0;
                    double dist = config.DirectionReversed
                        ? (frac - headPos + 1.0) % 1.0
                        : (headPos - frac + 1.0) % 1.0;

                    double tail = Math.Max(0.0, 1.0 - dist * 2.6);
                    tail = Math.Pow(tail, 2.2);

                    var bg = secondary.ScaleBrightness(brightness * 0.14);
                    var head = PcRgbColor.Lerp(secondary, primary, tail).ScaleBrightness(brightness);
                    destination[i] = PcRgbColor.Lerp(bg, head, tail);
                }
                break;
            }

            case PcRgbEffectType.Twinkle:
            {
                double rate = timeSeconds * speedFactor * 2.4;
                var ambient = primary.ScaleBrightness(brightness * 0.18);
                for (int i = 0; i < count; i++)
                {
                    // Deterministic pseudo-random per-LED sparkle phase (smooth, zero flicker)
                    double seed = ((i * 2654435761u) & 0xFFFF) / 65535.0;
                    double sparkle = Math.Sin(rate * (0.7 + seed * 1.3) + seed * Math.PI * 8.0);
                    double intensity = sparkle > 0.35 ? Math.Pow((sparkle - 0.35) / 0.65, 2.0) : 0.0;
                    var sparkColor = (i % 3 == 0 ? secondary : PcRgbColor.Lerp(primary, PcRgbColor.White, 0.45))
                        .ScaleBrightness(brightness);
                    destination[i] = PcRgbColor.Lerp(ambient, sparkColor, intensity);
                }
                break;
            }

            case PcRgbEffectType.AudioPulse:
            {
                double peak = Math.Clamp(telemetry.AudioPeak, 0.0, 1.0);
                // Smooth perceptual boost so quiet music still shows vivid motion
                double level = Math.Clamp(Math.Pow(peak, 0.65) * 1.15, 0.0, 1.0);
                double center = (count - 1) * 0.5;
                double half = Math.Max(1.0, count * 0.5);

                for (int i = 0; i < count; i++)
                {
                    double normDist = count > 1 ? Math.Abs(i - center) / half : 0.0;
                    double lit = Math.Clamp((level - normDist * 0.85) * 3.2, 0.0, 1.0);
                    var baseGlow = primary.ScaleBrightness(brightness * (0.12 + 0.25 * level));
                    var beatColor = PcRgbColor.Lerp(primary, secondary, normDist).ScaleBrightness(brightness);
                    destination[i] = PcRgbColor.Lerp(baseGlow, beatColor, lit);
                }
                break;
            }

            case PcRgbEffectType.ThermalCpu:
            {
                double t = Math.Clamp(telemetry.CpuThermalNormalized, 0.0, 1.0);
                var cool = new PcRgbColor(0, 196, 255);      // < 42 C
                var normal = new PcRgbColor(16, 224, 130);   // ~ 55 C
                var warm = new PcRgbColor(255, 176, 0);      // ~ 70 C
                var hot = new PcRgbColor(255, 36, 48);       // > 82 C

                PcRgbColor thermalColor;
                if (t < 0.35)
                    thermalColor = PcRgbColor.Lerp(cool, normal, t / 0.35);
                else if (t < 0.70)
                    thermalColor = PcRgbColor.Lerp(normal, warm, (t - 0.35) / 0.35);
                else
                    thermalColor = PcRgbColor.Lerp(warm, hot, (t - 0.70) / 0.30);

                // Subtle organic heartbeat that speeds up slightly under high load
                double pulse = 0.86 + 0.14 * Math.Sin(timeSeconds * (1.8 + t * 3.0));
                destination.Fill(thermalColor.ScaleBrightness(brightness * pulse));
                break;
            }

            case PcRgbEffectType.ScreenAmbilight:
            {
                var left = telemetry.ScreenLeftColor;
                var mid = telemetry.ScreenDominantColor;
                var right = telemetry.ScreenRightColor;

                for (int i = 0; i < count; i++)
                {
                    double frac = count > 1 ? (double)i / (count - 1) : 0.5;
                    PcRgbColor c = frac < 0.5
                        ? PcRgbColor.Lerp(left, mid, frac * 2.0)
                        : PcRgbColor.Lerp(mid, right, (frac - 0.5) * 2.0);
                    destination[i] = c.ScaleBrightness(brightness);
                }
                break;
            }

            case PcRgbEffectType.WinterAurora:
            {
                var emerald = new PcRgbColor(0, 238, 152);
                var glacier = new PcRgbColor(56, 189, 248);
                var violet = new PcRgbColor(139, 92, 246);
                double p1 = timeSeconds * speedFactor * 0.9 * dir;
                double p2 = timeSeconds * speedFactor * 0.55 * -dir;

                for (int i = 0; i < count; i++)
                {
                    double frac = count > 1 ? (double)i / count : 0.0;
                    double w1 = 0.5 + 0.5 * Math.Sin(frac * Math.PI * 2.0 + p1);
                    double w2 = 0.5 + 0.5 * Math.Cos(frac * Math.PI * 3.0 + p2);
                    var blend1 = PcRgbColor.Lerp(glacier, emerald, w1);
                    var final = PcRgbColor.Lerp(blend1, violet, w2 * 0.55);
                    destination[i] = final.ScaleBrightness(brightness * (0.72 + 0.28 * w1));
                }
                break;
            }

            default:
                destination.Fill(primary.ScaleBrightness(brightness));
                break;
        }
    }

    public static bool RequiresAnimationLoop(PcRgbEffectConfig config)
    {
        if (config.UseHardwareMode) return false;
        return config.Effect is not (PcRgbEffectType.Static or PcRgbEffectType.Off);
    }
}
