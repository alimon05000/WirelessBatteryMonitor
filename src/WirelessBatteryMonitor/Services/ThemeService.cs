using System.Windows;
using Microsoft.Win32;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services;

/// <summary>
/// Manages Light, Dark, and System theme synchronization with Windows 10/11 Personalize registry keys.
/// Tracks both AppsUseLightTheme (for main window/flyout) and SystemUsesLightTheme (for taskbar strip contrast).
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private readonly SettingsService _settingsService;
    private ResourceDictionary? _currentThemeDict;
    private bool _disposed;

    public bool IsDarkTheme { get; private set; }
    public bool IsTaskbarDark { get; private set; }

    public event EventHandler<bool>? ThemeChanged;
    public event EventHandler<bool>? TaskbarThemeChanged;

    public ThemeService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public void ApplyCurrentTheme()
    {
        bool appDark = ResolveAppDarkTheme(_settingsService.Current.Theme);
        bool taskbarDark = IsWindowsSystemDark();

        bool appChanged = _currentThemeDict is null || IsDarkTheme != appDark;
        bool tbChanged = IsTaskbarDark != taskbarDark;

        IsDarkTheme = appDark;
        IsTaskbarDark = taskbarDark;

        if (appChanged && System.Windows.Application.Current is { } app)
        {
            var uri = new Uri(
                appDark ? "pack://application:,,,/WirelessBatteryMonitor;component/Themes/DarkTheme.xaml"
                        : "pack://application:,,,/WirelessBatteryMonitor;component/Themes/LightTheme.xaml",
                UriKind.Absolute);

            var newDict = new ResourceDictionary { Source = uri };
            var merged = app.Resources.MergedDictionaries;

            // Remove any existing Light/Dark theme dictionaries (including the initial one from App.xaml)
            // so the new theme dictionary is never shadowed by a later MergedDictionary!
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                var src = merged[i].Source?.OriginalString;
                if (src is not null &&
                    (src.Contains("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                     src.Contains("LightTheme.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    merged.RemoveAt(i);
                }
            }

            merged.Insert(0, newDict);
            _currentThemeDict = newDict;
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

    private static bool ResolveAppDarkTheme(AppTheme theme) => theme switch
    {
        AppTheme.Light => false,
        AppTheme.Dark => true,
        _ => IsWindowsAppsDark()
    };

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
