using WirelessBatteryMonitor.Localization;
using System.Globalization;
using System.Text.Json.Serialization;

namespace WirelessBatteryMonitor.Models;

/// <summary>
/// Allocation-free 24-bit RGB color with HSV, HEX, and OpenRGB wire format conversions.
/// </summary>
public readonly record struct PcRgbColor(byte R, byte G, byte B)
{
    public static readonly PcRgbColor Black = new(0, 0, 0);
    public static readonly PcRgbColor White = new(255, 255, 255);
    public static readonly PcRgbColor Cyan = new(0, 240, 255);
    public static readonly PcRgbColor Magenta = new(255, 28, 247);

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>OpenRGB wire format: 0x00BBGGRR (R in low byte, G in byte 1, B in byte 2).</summary>
    public uint ToOpenRgbUint32() => (uint)(R | (G << 8) | (B << 16));

    public static PcRgbColor FromOpenRgbUint32(uint value) => new(
        (byte)(value & 0xFF),
        (byte)((value >> 8) & 0xFF),
        (byte)((value >> 16) & 0xFF));

    public static PcRgbColor FromHex(string? hex, PcRgbColor fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return fallback;

        string clean = hex.Trim().TrimStart('#');
        if (clean.Length == 3)
        {
            clean = string.Create(6, clean, static (dst, src) =>
            {
                dst[0] = src[0]; dst[1] = src[0];
                dst[2] = src[1]; dst[3] = src[1];
                dst[4] = src[2]; dst[5] = src[2];
            });
        }

        if (clean.Length == 8)
            clean = clean[2..]; // strip alpha prefix if #AARRGGBB

        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            return new PcRgbColor(r, g, b);
        }

        return fallback;
    }

    public PcRgbColor ScaleBrightness(double factor)
    {
        double f = Math.Clamp(factor, 0.0, 1.0);
        return new PcRgbColor(
            (byte)Math.Clamp((int)Math.Round(R * f), 0, 255),
            (byte)Math.Clamp((int)Math.Round(G * f), 0, 255),
            (byte)Math.Clamp((int)Math.Round(B * f), 0, 255));
    }

    public static PcRgbColor Lerp(PcRgbColor a, PcRgbColor b, double t)
    {
        double k = Math.Clamp(t, 0.0, 1.0);
        return new PcRgbColor(
            (byte)Math.Clamp((int)Math.Round(a.R + (b.R - a.R) * k), 0, 255),
            (byte)Math.Clamp((int)Math.Round(a.G + (b.G - a.G) * k), 0, 255),
            (byte)Math.Clamp((int)Math.Round(a.B + (b.B - a.B) * k), 0, 255));
    }

    public static PcRgbColor FromHsv(double hueDegrees, double saturation, double value)
    {
        double h = ((hueDegrees % 360.0) + 360.0) % 360.0;
        double s = Math.Clamp(saturation, 0.0, 1.0);
        double v = Math.Clamp(value, 0.0, 1.0);

        double c = v * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = v - c;

        double r1, g1, b1;
        if (h < 60.0) { r1 = c; g1 = x; b1 = 0; }
        else if (h < 120.0) { r1 = x; g1 = c; b1 = 0; }
        else if (h < 180.0) { r1 = 0; g1 = c; b1 = x; }
        else if (h < 240.0) { r1 = 0; g1 = x; b1 = c; }
        else if (h < 300.0) { r1 = x; g1 = 0; b1 = c; }
        else { r1 = c; g1 = 0; b1 = x; }

        return new PcRgbColor(
            (byte)Math.Clamp((int)Math.Round((r1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round((g1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp((int)Math.Round((b1 + m) * 255.0), 0, 255));
    }

    public void ToHsv(out double hue, out double saturation, out double value)
    {
        double r = R / 255.0;
        double g = G / 255.0;
        double b = B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        value = max;
        saturation = max <= 0.0001 ? 0.0 : delta / max;

        if (delta <= 0.0001)
        {
            hue = 0.0;
            return;
        }

        if (Math.Abs(max - r) < 0.0001)
            hue = 60.0 * (((g - b) / delta) % 6.0);
        else if (Math.Abs(max - g) < 0.0001)
            hue = 60.0 * (((b - r) / delta) + 2.0);
        else
            hue = 60.0 * (((r - g) / delta) + 4.0);

        if (hue < 0.0) hue += 360.0;
    }

    public System.Windows.Media.Color ToMediaColor() =>
        System.Windows.Media.Color.FromRgb(R, G, B);
}

public enum PcRgbEffectType
{
    Static = 0,
    Breathing = 1,
    RainbowWave = 2,
    SpectrumCycle = 3,
    GradientFlow = 4,
    Comet = 5,
    Twinkle = 6,
    AudioPulse = 7,
    ThermalCpu = 8,
    ScreenAmbilight = 9,
    WinterAurora = 10,
    Off = 11
}

public enum PcRgbBackendKind
{
    OpenRgbSdk = 0,
    WindowsDynamicLighting = 1,
    NativeUsbHid = 2
}

public enum PcRgbDeviceCategory
{
    Motherboard = 0,
    FansAndArgb = 1,
    Cooler = 2,
    Ram = 3,
    Gpu = 4,
    LedStrip = 5,
    Case = 6,
    Peripheral = 7,
    Light = 8,
    Other = 9
}

public sealed record PcRgbEffectDescriptor(
    PcRgbEffectType Effect,
    string DisplayName,
    string Description,
    string Glyph,
    bool UsesPrimaryColor,
    bool UsesSecondaryColor,
    bool IsAnimated,
    bool UsesDirection);

public sealed record PcRgbZoneInfo(
    int Index,
    string Name,
    int LedStartIndex,
    int LedCount,
    int LedsMin,
    int LedsMax,
    int ZoneType)
{
    public bool IsResizable => LedsMax > LedsMin && LedsMax > 1;
}

public sealed record PcRgbHardwareModeInfo(
    int Index,
    string Name,
    uint Flags,
    uint SpeedMin,
    uint SpeedMax,
    uint Speed,
    uint BrightnessMin,
    uint BrightnessMax,
    uint Brightness,
    uint Direction,
    uint ColorMode,
    uint ColorsMin,
    uint ColorsMax,
    IReadOnlyList<PcRgbColor> Colors,
    int RawValue = 0)
{
    public const uint FlagHasSpeed = 1u << 0;
    public const uint FlagHasDirectionLr = 1u << 1;
    public const uint FlagHasDirectionUd = 1u << 2;
    public const uint FlagHasDirectionHv = 1u << 3;
    public const uint FlagHasBrightness = 1u << 4;
    public const uint FlagHasPerLedColor = 1u << 5;
    public const uint FlagHasModeSpecificColor = 1u << 6;
    public const uint FlagHasRandomColor = 1u << 7;
    public const uint FlagManualSave = 1u << 8;

    public bool HasSpeed => (Flags & FlagHasSpeed) != 0;
    public bool HasBrightness => (Flags & FlagHasBrightness) != 0;
    public bool HasPerLedColor => (Flags & FlagHasPerLedColor) != 0;
    public bool HasModeSpecificColor => (Flags & FlagHasModeSpecificColor) != 0;
    public bool SupportsManualSave => (Flags & FlagManualSave) != 0;
}

public sealed class PcRgbDeviceDescriptor
{
    public string Id { get; init; } = string.Empty;
    public PcRgbBackendKind Backend { get; init; }
    public PcRgbDeviceCategory Category { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Vendor { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Location { get; init; } = string.Empty;
    public int LedCount { get; init; }
    public IReadOnlyList<PcRgbZoneInfo> Zones { get; init; } = Array.Empty<PcRgbZoneInfo>();
    public IReadOnlyList<PcRgbHardwareModeInfo> HardwareModes { get; init; } = Array.Empty<PcRgbHardwareModeInfo>();
    public int ActiveHardwareModeIndex { get; init; }
    public bool SupportsDirectMode { get; init; } = true;
    public bool SupportsHardwareModes { get; init; }
    public bool SupportsSaveToFlash { get; init; }
    public int OpenRgbIndex { get; init; } = -1;
    public string NativeId { get; init; } = string.Empty;
    public ushort UsbVendorId { get; init; }
    public ushort UsbProductId { get; init; }
}

public sealed class PcRgbEffectConfig
{
    public PcRgbEffectType Effect { get; set; } = PcRgbEffectType.RainbowWave;
    public string PrimaryColorHex { get; set; } = "#00F0FF";
    public string SecondaryColorHex { get; set; } = "#FF1CF7";
    public int Brightness { get; set; } = 90;
    public int Speed { get; set; } = 55;
    public bool DirectionReversed { get; set; } = false;
    public bool UseHardwareMode { get; set; } = false;
    public int HardwareModeIndex { get; set; } = 0;
    public string HardwareModeName { get; set; } = string.Empty;

    [JsonIgnore]
    public PcRgbColor PrimaryColor => PcRgbColor.FromHex(PrimaryColorHex, PcRgbColor.Cyan);

    [JsonIgnore]
    public PcRgbColor SecondaryColor => PcRgbColor.FromHex(SecondaryColorHex, PcRgbColor.Magenta);

    public PcRgbEffectConfig Clone() => new()
    {
        Effect = Effect,
        PrimaryColorHex = PrimaryColorHex,
        SecondaryColorHex = SecondaryColorHex,
        Brightness = Brightness,
        Speed = Speed,
        DirectionReversed = DirectionReversed,
        UseHardwareMode = UseHardwareMode,
        HardwareModeIndex = HardwareModeIndex,
        HardwareModeName = HardwareModeName
    };

    public void Normalize()
    {
        if (!Enum.IsDefined(typeof(PcRgbEffectType), Effect))
            Effect = PcRgbEffectType.RainbowWave;

        PrimaryColorHex = PcRgbColor.FromHex(PrimaryColorHex, PcRgbColor.Cyan).ToHex();
        SecondaryColorHex = PcRgbColor.FromHex(SecondaryColorHex, PcRgbColor.Magenta).ToHex();
        Brightness = Math.Clamp(Brightness, 0, 100);
        Speed = Math.Clamp(Speed, 1, 100);
        HardwareModeIndex = Math.Max(0, HardwareModeIndex);
        HardwareModeName ??= string.Empty;
    }
}

public sealed class PcRgbDeviceOverride
{
    public string DeviceId { get; set; } = string.Empty;
    public bool SyncWithMaster { get; set; } = true;
    public bool IsEnabled { get; set; } = true;
    public PcRgbEffectConfig CustomConfig { get; set; } = new();

    public void Normalize()
    {
        DeviceId ??= string.Empty;
        CustomConfig ??= new PcRgbEffectConfig();
        CustomConfig.Normalize();
    }
}

public sealed class PcRgbPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = UiText.Get("Пресет");
    public string Badge { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public PcRgbEffectConfig Config { get; set; } = new();

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id))
            Id = Guid.NewGuid().ToString("N")[..8];
        if (string.IsNullOrWhiteSpace(Name))
            Name = UiText.Get("Пресет");
        Badge ??= string.Empty;
        Config ??= new PcRgbEffectConfig();
        Config.Normalize();
    }
}

public sealed class PcRgbSettings
{
    public bool Enabled { get; set; } = true;
    public bool AutoStartOpenRgbEngine { get; set; } = false;
    public bool RestoreOnStartup { get; set; } = true;
    public string OpenRgbHost { get; set; } = "127.0.0.1";
    public int OpenRgbPort { get; set; } = 6742;
    public int TargetFps { get; set; } = 30;
    public PcRgbEffectConfig MasterConfig { get; set; } = new()
    {
        Effect = PcRgbEffectType.GradientFlow,
        PrimaryColorHex = "#00F0FF",
        SecondaryColorHex = "#FF1CF7",
        Brightness = 90,
        Speed = 55
    };
    public Dictionary<string, PcRgbDeviceOverride> DeviceOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<PcRgbPreset> CustomPresets { get; set; } = new();

    public void Normalize()
    {
        OpenRgbHost = string.IsNullOrWhiteSpace(OpenRgbHost) ? "127.0.0.1" : OpenRgbHost.Trim();
        OpenRgbPort = Math.Clamp(OpenRgbPort, 1024, 65535);
        TargetFps = Math.Clamp(TargetFps, 10, 60);
        MasterConfig ??= new PcRgbEffectConfig();
        MasterConfig.Normalize();

        DeviceOverrides ??= new Dictionary<string, PcRgbDeviceOverride>(StringComparer.OrdinalIgnoreCase);
        foreach (var ov in DeviceOverrides.Values)
            ov?.Normalize();

        CustomPresets ??= new List<PcRgbPreset>();
        foreach (var preset in CustomPresets)
            preset?.Normalize();
    }
}

public readonly record struct PcRgbTelemetrySample(
    double AudioPeak,
    double CpuThermalNormalized,
    double CpuTemperatureCelsius,
    PcRgbColor ScreenDominantColor,
    PcRgbColor ScreenLeftColor,
    PcRgbColor ScreenRightColor);

public sealed record PcHardwareRgbAudit(
    string MotherboardSummary,
    string GpuSummary,
    string RamSummary,
    IReadOnlyList<string> DetectedUsbRgbControllers,
    bool OpenRgbInstalled,
    bool OpenRgbRunning,
    bool OpenRgbServerConnected,
    string? OpenRgbExePath,
    string OpenRgbVersion,
    int WindowsDynamicLightingCount,
    bool WindowsDynamicLightingEnabled);

public static class PcRgbCatalog
{
    public static readonly IReadOnlyList<PcRgbEffectDescriptor> Effects =
    [
        new(PcRgbEffectType.Static, UiText.Get("Статический цвет"), UiText.Get("Ровное свечение одним выбранным цветом (0% нагрузки)"), "\uE790", true, false, false, false),
        new(PcRgbEffectType.Breathing, UiText.Get("Плавное дыхание"), UiText.Get("Мягкое затухание и разгорание одного или двух цветов"), "\uE945", true, true, true, false),
        new(PcRgbEffectType.RainbowWave, UiText.Get("Радужная волна"), UiText.Get("Плавный перелив всего спектра по всем кулерам и лентам"), "\uE706", false, false, true, true),
        new(PcRgbEffectType.SpectrumCycle, UiText.Get("Смена спектра"), UiText.Get("Синхронная медленная смена оттенков по всему корпусу"), "\uE777", false, false, true, false),
        new(PcRgbEffectType.GradientFlow, UiText.Get("Градиент (2 цвета)"), UiText.Get("Живая волна между основным и дополнительным цветом"), "\uE91B", true, true, true, true),
        new(PcRgbEffectType.Comet, UiText.Get("Бегущая комета"), UiText.Get("Яркий светящийся шлейф, бегущий по кольцу кулеров"), "\uE945", true, true, true, true),
        new(PcRgbEffectType.Twinkle, UiText.Get("Звёздные искры"), UiText.Get("Мерцающие вспышки на мягком фоновом свечении"), "\uE734", true, true, true, false),
        new(PcRgbEffectType.AudioPulse, UiText.Get("Цветомузыка"), UiText.Get("Реакция кулеров и лент на ритм музыки и звуки игр"), "\uE767", true, true, true, false),
        new(PcRgbEffectType.ThermalCpu, UiText.Get("Температура ПК"), UiText.Get("Холодный синий → зелёный → янтарный → красный по нагреву"), "\uE9CA", false, false, true, false),
        new(PcRgbEffectType.ScreenAmbilight, UiText.Get("Амбилайт экрана"), UiText.Get("Корпус и кулеры подстраиваются под цвета на мониторе"), "\uE7F4", false, false, true, false),
        new(PcRgbEffectType.WinterAurora, UiText.Get("Северное сияние"), UiText.Get("Изумрудно-ледяные переливы в стиле полярной авроры"), "\uEA80", false, false, true, true),
        new(PcRgbEffectType.Off, UiText.Get("Выкл (Ночной режим)"), UiText.Get("Полностью гасит всю RGB-подсветку ПК в 1 клик"), "\uE708", false, false, false, false)
    ];

    public static readonly IReadOnlyList<string> QuickSwatches =
    [
        "#FF2A4D", // Neon Red
        "#FF6B00", // Flame Orange
        "#FFD000", // Solar Gold
        "#84CC16", // Toxic Lime
        "#00E676", // Emerald Matrix
        "#00F0FF", // Cyber Cyan
        "#38BDF8", // Ice Sky
        "#2563EB", // Royal Blue
        "#6366F1", // Indigo
        "#A855F7", // Ultraviolet
        "#FF1CF7", // Neon Magenta
        "#FF4D94", // Hot Pink
        "#FFE4B5", // Warm White
        "#FFFFFF"  // Pure White
    ];

    public static readonly IReadOnlyList<PcRgbPreset> BuiltInPresets =
    [
        new()
        {
            Id = "builtin-cyberpunk",
            Name = UiText.Get("Киберпанк"),
            Badge = UiText.Get("Градиент"),
            IsBuiltIn = true,
            Config = new() { Effect = PcRgbEffectType.GradientFlow, PrimaryColorHex = "#00F0FF", SecondaryColorHex = "#FF1CF7", Brightness = 95, Speed = 58 }
        },
        new()
        {
            Id = "builtin-rainbow",
            Name = UiText.Get("Радуга ARGB"),
            Badge = UiText.Get("Волна"),
            IsBuiltIn = true,
            Config = new() { Effect = PcRgbEffectType.RainbowWave, PrimaryColorHex = "#00F0FF", SecondaryColorHex = "#A855F7", Brightness = 92, Speed = 55 }
        },
        new()
        {
            Id = "builtin-aurora",
            Name = UiText.Get("Северное сияние"),
            Badge = UiText.Get("Аврора"),
            IsBuiltIn = true,
            Config = new() { Effect = PcRgbEffectType.WinterAurora, PrimaryColorHex = "#00E676", SecondaryColorHex = "#38BDF8", Brightness = 88, Speed = 42 }
        },
        new()
        {
            Id = "builtin-fire",
            Name = UiText.Get("Огненный шторм"),
            Badge = UiText.Get("Комета"),
            IsBuiltIn = true,
            Config = new() { Effect = PcRgbEffectType.Comet, PrimaryColorHex = "#FF3B00", SecondaryColorHex = "#FFB800", Brightness = 95, Speed = 68 }
        },
        new()
        {
            Id = "builtin-ice",
            Name = UiText.Get("Ледяной кристалл"),
            Badge = UiText.Get("Дыхание"),
            IsBuiltIn = true,
            Config = new() { Effect = PcRgbEffectType.Breathing, PrimaryColorHex = "#38BDF8", SecondaryColorHex = "#E0F2FE", Brightness = 85, Speed = 40 }
        },
        new()
        {
            Id = "builtin-music",
            Name = UiText.Get("Цветомузыка"),
            Badge = UiText.Get("Аудио"),
            IsBuiltIn = true,
            Config = new() { Effect = PcRgbEffectType.AudioPulse, PrimaryColorHex = "#A855F7", SecondaryColorHex = "#00F0FF", Brightness = 100, Speed = 75 }
        },
        new()
        {
            Id = "builtin-ambilight",
            Name = UiText.Get("Амбилайт экрана"),
            Badge = UiText.Get("Монитор"),
            IsBuiltIn = true,
            Config = new() { Effect = PcRgbEffectType.ScreenAmbilight, PrimaryColorHex = "#60CDFF", SecondaryColorHex = "#FFFFFF", Brightness = 92, Speed = 65 }
        },
        new()
        {
            Id = "builtin-off",
            Name = UiText.Get("Ночной (Выкл)"),
            Badge = "0%",
            IsBuiltIn = true,
            Config = new() { Effect = PcRgbEffectType.Off, PrimaryColorHex = "#000000", SecondaryColorHex = "#000000", Brightness = 0, Speed = 1 }
        }
    ];

    public static PcRgbEffectDescriptor GetEffectDescriptor(PcRgbEffectType effect) =>
        Effects.FirstOrDefault(e => e.Effect == effect) ?? Effects[0];

    public static string GetCategoryLabel(PcRgbDeviceCategory category) => category switch
    {
        PcRgbDeviceCategory.Motherboard => UiText.Get("Материнская плата"),
        PcRgbDeviceCategory.FansAndArgb => UiText.Get("Кулеры / ARGB-хаб"),
        PcRgbDeviceCategory.Cooler => UiText.Get("Охлаждение / СЖО"),
        PcRgbDeviceCategory.Ram => UiText.Get("Оперативная память"),
        PcRgbDeviceCategory.Gpu => UiText.Get("Видеокарта"),
        PcRgbDeviceCategory.LedStrip => UiText.Get("LED-лента"),
        PcRgbDeviceCategory.Case => UiText.Get("Корпус ПК"),
        PcRgbDeviceCategory.Peripheral => UiText.Get("Периферия"),
        PcRgbDeviceCategory.Light => UiText.Get("Освещение"),
        _ => UiText.Get("RGB-контроллер")
    };

    public static string GetCategoryGlyph(PcRgbDeviceCategory category) => category switch
    {
        PcRgbDeviceCategory.Motherboard => "\uE950",
        PcRgbDeviceCategory.FansAndArgb => "\uE9CA",
        PcRgbDeviceCategory.Cooler => "\uE9CA",
        PcRgbDeviceCategory.Ram => "\uE964",
        PcRgbDeviceCategory.Gpu => "\uE7F4",
        PcRgbDeviceCategory.LedStrip => "\uE706",
        PcRgbDeviceCategory.Case => "\uE7F8",
        PcRgbDeviceCategory.Peripheral => "\uE7FC",
        PcRgbDeviceCategory.Light => "\uEA80",
        _ => "\uE706"
    };

    public static string GetBackendLabel(PcRgbBackendKind backend) => backend switch
    {
        PcRgbBackendKind.OpenRgbSdk => "OpenRGB SDK",
        PcRgbBackendKind.WindowsDynamicLighting => "Win11 Dynamic Lighting",
        PcRgbBackendKind.NativeUsbHid => UiText.Get("USB ARGB (Прямой)"),
        _ => "RGB"
    };
}
