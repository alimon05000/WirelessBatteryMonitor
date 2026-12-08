using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services;

/// <summary>
/// Persists application settings atomically in %APPDATA%\WirelessBatteryMonitor\settings.json
/// so user configuration is preserved across application updates.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private readonly string _settingsFilePath;

    public AppSettings Current { get; private set; }

    public string SettingsFilePath => _settingsFilePath;

    public event EventHandler<AppSettings>? SettingsChanged;

    public SettingsService(string? customSettingsFilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(customSettingsFilePath))
        {
            _settingsFilePath = customSettingsFilePath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var folder = Path.Combine(appData, "WirelessBatteryMonitor");
            _settingsFilePath = Path.Combine(folder, "settings.json");
        }

        Current = LoadInternal(out bool needsPersist);
        if (needsPersist)
        {
            try { Save(); } catch { }
        }
    }

    private AppSettings LoadInternal(out bool needsPersist)
    {
        needsPersist = false;
        lock (_sync)
        {
            try
            {
                if (File.Exists(_settingsFilePath))
                {
                    var json = File.ReadAllText(_settingsFilePath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                    if (loaded is not null)
                    {
                        loaded.Normalize();

                        // One-time v1.8.1 update migration: enable Winter Snow mode by default for existing users upgrading.
                        // Once applied, turning Snow off manually is permanently respected on future launches.
                        if (!loaded.Winter.DefaultEnabledMigrationV181Applied)
                        {
                            loaded.Winter.Enabled = true;
                            loaded.Winter.DefaultEnabledMigrationV181Applied = true;
                            needsPersist = true;
                        }

                        return loaded;
                    }
                }
            }
            catch (Exception ex)
            {
                LogService.Warn($"Failed to read settings from {_settingsFilePath}: {ex.Message}");
            }

            var defaults = new AppSettings();
            defaults.Winter.Enabled = true;
            defaults.Winter.DefaultEnabledMigrationV181Applied = true;
            defaults.Normalize();
            return defaults;
        }
    }

    public void Save()
    {
        AppSettings snapshot;
        lock (_sync)
        {
            Current.Normalize();
            var dir = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(Current, JsonOptions);
            var tempPath = _settingsFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsFilePath, overwrite: true);
            snapshot = Current;
        }

        SettingsChanged?.Invoke(this, snapshot);
    }

    public void Update(Action<AppSettings> mutator)
    {
        lock (_sync)
        {
            mutator(Current);
            Current.Normalize();
        }

        Save();
    }
}
