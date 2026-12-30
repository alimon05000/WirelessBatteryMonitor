using System.Windows;
using Microsoft.Win32;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services;

/// <summary>
/// Manages all curated Liquid Glass themes (System, Apple Light, Apple OLED Dark, Midnight Ocean,
/// Nebula Violet, Emerald Forest, Sunset Amber, Sakura Glass, Nordic Frost) and Windows taskbar contrast.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private readonly SettingsService _settingsService;
    private ResourceDictionary? _currentThemeDict;
    private string _appliedThemeFile = string.Empty;
    private bool _disposed;

    public bool IsDarkTheme { get; private set; }
    public bool IsTaskbarDark { get; private set; }
    public AppTheme ActiveResolvedTheme { get; private set; } = AppTheme.Dark;

    public event EventHandler<bool>? ThemeChanged;
    public event EventHandler<bool>? TaskbarThemeChanged;

    public ThemeService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public static string ResolveThemeFileName(AppTheme theme, bool windowsAppsDark)
    {
        var resolved = theme == AppTheme.System
            ? (windowsAppsDark ? AppTheme.Dark : AppTheme.Light)
            : theme;

        return resolved switch
        {
            AppTheme.Light => "LightTheme.xaml",
            AppTheme.MidnightOcean => "MidnightOceanTheme.xaml",
            AppTheme.NebulaViolet => "NebulaVioletTheme.xaml",
            AppTheme.EmeraldForest => "EmeraldForestTheme.xaml",
            AppTheme.SunsetAmber => "SunsetAmberTheme.xaml",
            AppTheme.SakuraGlass => "SakuraGlassTheme.xaml",
            AppTheme.NordicFrost => "NordicFrostTheme.xaml",
            _ => "DarkTheme.xaml"
        };
    }

    public static bool IsDarkPalette(AppTheme theme, bool windowsAppsDark)
    {
        var resolved = theme == AppTheme.System
            ? (windowsAppsDark ? AppTheme.Dark : AppTheme.Light)
            : theme;

        return resolved is not (AppTheme.Light or AppTheme.SakuraGlass or AppTheme.NordicFrost);
    }

    public void ApplyCurrentTheme()
    {
        bool winDark = IsWindowsAppsDark();
        AppTheme selected = _settingsService.Current.Theme;
        string themeFile = ResolveThemeFileName(selected, winDark);
        bool appDark = IsDarkPalette(selected, winDark);
        bool taskbarDark = IsWindowsSystemDark();

        bool appChanged = _currentThemeDict is null ||
                          !string.Equals(_appliedThemeFile, themeFile, StringComparison.OrdinalIgnoreCase);
        bool tbChanged = IsTaskbarDark != taskbarDark;

        IsDarkTheme = appDark;
        IsTaskbarDark = taskbarDark;
        ActiveResolvedTheme = selected == AppTheme.System
            ? (winDark ? AppTheme.Dark : AppTheme.Light)
            : selected;

        if (appChanged && System.Windows.Application.Current is { } app)
        {
            var uri = new Uri(
                $"pack://application:,,,/WirelessBatteryMonitor;component/Themes/{themeFile}",
                UriKind.Absolute);

            var newDict = new ResourceDictionary { Source = uri };
            var merged = app.Resources.MergedDictionaries;

            // Remove any existing theme palette dictionaries (leaving Controls.xaml intact)
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                var src = merged[i].Source?.OriginalString;
                if (src is not null && src.EndsWith("Theme.xaml", StringComparison.OrdinalIgnoreCase))
                {
                    merged.RemoveAt(i);
                }
            }

            merged.Insert(0, newDict);
            _currentThemeDict = newDict;
            _appliedThemeFile = themeFile;
            ThemeChanged?.Invoke(this, IsDarkTheme);
        }

        if (tbChanged)
        {
            TaskbarThemeChanged?.Invoke(this, IsTaskbarDark);
        }
    }

    public static bool IsWindowsAppsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, writable: false);
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int i)
                return i == 0;
        }
        catch { }

        return true;
    }

    public static bool IsWindowsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, writable: false);
            var val = key?.GetValue("SystemUsesLightTheme");
            if (val is int i)
                return i == 0;
        }
        catch { }

        return IsWindowsAppsDark();
    }

    private void OnSettingsChanged(object? sender, AppSettings e)
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(ApplyCurrentTheme);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(ApplyCurrentTheme);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _settingsService.SettingsChanged -= OnSettingsChanged;
    }
}
