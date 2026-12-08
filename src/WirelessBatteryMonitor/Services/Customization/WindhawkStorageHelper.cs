using System.IO;
using System.Text;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Customization;

/// <summary>
/// Pure, deterministic, 100% unit-testable helpers matching official Windhawk storage conventions
/// (windhawk.ini parsing, compiled DLL naming, monotonic SettingsChangeTime, portable INI read/write,
/// and official Liquid Glass preset assembly).
/// </summary>
public static class WindhawkStorageHelper
{
    public sealed record ParsedWindhawkIni(bool Portable, string AppDataPath, string RegistryRoot);

    /// <summary>
    /// Parses &lt;installRoot&gt;\windhawk.ini [Storage] section identically to Windhawk's storage.rs.
    /// </summary>
    public static ParsedWindhawkIni ParseWindhawkIni(string? iniContent, string installRoot)
    {
        bool portable = false;
        string rawAppData = @"%ProgramData%\Windhawk";
        string registryRoot = @"HKLM\SOFTWARE\Windhawk";

        if (!string.IsNullOrWhiteSpace(iniContent))
        {
            bool inStorage = false;
            foreach (var rawLine in iniContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                    continue;

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    inStorage = line.Equals("[Storage]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inStorage)
                    continue;

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;

                string key = line[..eq].Trim();
                string val = line[(eq + 1)..].Trim();

                if (key.Equals("Portable", StringComparison.OrdinalIgnoreCase))
                    portable = int.TryParse(val, out int p) && p != 0;
                else if (key.Equals("AppDataPath", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(val))
                    rawAppData = val;
                else if (key.Equals("RegistryKey", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(val))
                    registryRoot = val;
            }
        }

        string expanded = Environment.ExpandEnvironmentVariables(rawAppData);
        string resolvedAppData = Path.IsPathRooted(expanded)
            ? expanded
            : Path.GetFullPath(Path.Combine(installRoot, expanded));

        return new ParsedWindhawkIni(portable, resolvedAppData, registryRoot);
    }

    /// <summary>
    /// Formats a compiled Windhawk DLL filename identically to windhawk-core domain/dll_name.rs:
    /// "&lt;mod_id&gt;_&lt;version&gt;_&lt;6 digits&gt;.dll".
    /// </summary>
    public static string BuildCompiledDllName(string modId, string version, int randomSixDigits)
    {
        int suffix = Math.Clamp(randomSixDigits, 100_000, 999_999);
        return $"{modId}_{version}_{suffix}.dll";
    }

    /// <summary>
    /// Computes the next monotonic SettingsChangeTime value identically to Windhawk's services/mods.rs:
    /// Unix seconds masked to positive signed 32-bit int, strictly advancing past previous even within the same second.
    /// Windhawk Engine hot-reloads a mod's settings immediately when this value changes!
    /// </summary>
    public static int ComputeNextSettingsChangeTime(long nowUnixMs, int? previous)
    {
        int nowSec = (int)((nowUnixMs / 1000L) & 0x7FFF_FFFF);
        if (previous.HasValue && previous.Value >= nowSec)
        {
            return unchecked(previous.Value + 1) & 0x7FFF_FFFF;
        }
        return nowSec;
    }

    /// <summary>
    /// Splits a Windhawk RegistryKey string (e.g. "HKLM\SOFTWARE\Windhawk") into hive prefix and subkey.
    /// </summary>
    public static (string Hive, string SubKey) SplitRegistryRoot(string registryRoot)
    {
        if (string.IsNullOrWhiteSpace(registryRoot))
            return ("HKLM", @"SOFTWARE\Windhawk");

        int idx = registryRoot.IndexOf('\\');
        if (idx <= 0)
            return (registryRoot.Trim().ToUpperInvariant(), string.Empty);

        return (registryRoot[..idx].Trim().ToUpperInvariant(), registryRoot[(idx + 1)..].Trim('\\'));
    }

    /// <summary>
    /// Reads key/value pairs from a specific [Section] of a portable Windhawk INI file.
    /// </summary>
    public static Dictionary<string, string> ReadIniSection(string? iniContent, string sectionName)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(iniContent))
            return map;

        bool inSection = false;
        string header = $"[{sectionName}]";

        foreach (var rawLine in iniContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inSection = line.Equals(header, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSection)
                continue;

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            string key = line[..eq].Trim();
            string val = line[(eq + 1)..];
            map[key] = val;
        }

        return map;
    }

    /// <summary>
    /// Updates or creates [Mod] and [Settings] sections in a portable Windhawk mod INI file cleanly.
    /// </summary>
    public static string BuildPortableModIni(
        IReadOnlyDictionary<string, string> modSection,
        IReadOnlyDictionary<string, string> settingsSection)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[Mod]");
        foreach (var kv in modSection)
            sb.Append(kv.Key).Append('=').AppendLine(kv.Value);

        sb.AppendLine();
        sb.AppendLine("[Settings]");
        foreach (var kv in settingsSection)
            sb.Append(kv.Key).Append('=').AppendLine(kv.Value);

        return sb.ToString();
    }

    /// <summary>
    /// Checks whether a downloaded precompiled DLL buffer has a valid Windows PE ("MZ") header and sane length.
    /// </summary>
    public static bool IsValidPeDllBytes(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 4096 && bytes[0] == (byte)'M' && bytes[1] == (byte)'Z';

    /// <summary>
    /// Builds the official recommended 5-mod "Liquid Glass + WindowGlass + macOS Dock" preset operations.
    /// </summary>
    public static List<WindhawkModOperation> BuildRecommendedLiquidGlassPreset()
    {
        var ops = new List<WindhawkModOperation>(5);

        var tb = WindowsCustomizationCatalog.GetDescriptor(WindowsCustomizationCatalog.TaskbarStylerId);
        ops.Add(new WindhawkModOperation
        {
            ModId = tb.ModId,
            Enable = true,
            Version = tb.FallbackVersion,
            Include = tb.DefaultInclude,
            Architecture = tb.DefaultArchitecture,
            UpdateSettings = true,
            StringSettings = { ["theme"] = "LiquidGlass2" }
        });

        var sm = WindowsCustomizationCatalog.GetDescriptor(WindowsCustomizationCatalog.StartMenuStylerId);
        ops.Add(new WindhawkModOperation
        {
            ModId = sm.ModId,
            Enable = true,
            Version = sm.FallbackVersion,
            Include = sm.DefaultInclude,
            Architecture = sm.DefaultArchitecture,
            UpdateSettings = true,
            StringSettings = { ["theme"] = "LiquidGlass2" }
        });

        var nc = WindowsCustomizationCatalog.GetDescriptor(WindowsCustomizationCatalog.NotificationCenterStylerId);
        ops.Add(new WindhawkModOperation
        {
            ModId = nc.ModId,
            Enable = true,
            Version = nc.FallbackVersion,
            Include = nc.DefaultInclude,
            Architecture = nc.DefaultArchitecture,
            UpdateSettings = true,
            StringSettings =
            {
                ["theme"] = "WindowGlass",
                ["styleConstants[0]"] = "Background=$Glass"
            }
        });

        var dock = WindowsCustomizationCatalog.GetDescriptor(WindowsCustomizationCatalog.TaskbarDockAnimationId);
        ops.Add(new WindhawkModOperation
        {
            ModId = dock.ModId,
            Enable = true,
            Version = dock.FallbackVersion,
            Include = dock.DefaultInclude,
            Architecture = dock.DefaultArchitecture,
            UpdateSettings = true,
            IntSettings =
            {
                ["AnimationType"] = 0,
                ["MaxScale"] = 130,
                ["EffectRadius"] = 100,
                ["SpacingFactor"] = 50,
                ["BounceDelay"] = 500,
                ["FocusDuration"] = 150,
                ["MirrorForTopTaskbar"] = 0,
                ["DisableVerticalBounce"] = 0,
                ["TaskbarLabelsMode"] = 0,
                ["ExcludeSystemButtonsMode"] = 3,
                ["LerpSpeed"] = 60,
                ["DisableBounce"] = 0
            }
        });

        var fe = WindowsCustomizationCatalog.GetDescriptor(WindowsCustomizationCatalog.FileExplorerStylerId);
        ops.Add(new WindhawkModOperation
        {
            ModId = fe.ModId,
            Enable = true,
            Version = fe.FallbackVersion,
            Include = fe.DefaultInclude,
            Architecture = fe.DefaultArchitecture,
            UpdateSettings = true,
            StringSettings =
            {
                ["theme"] = "LiquidGlass",
                ["backgroundTranslucentEffect"] = "acrylicblur",
                ["backgroundTranslucentEffectRegion"] = ""
            }
        });

        return ops;
    }
}
