using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace WirelessBatteryMonitor.Services;

/// <summary>
/// Manages Windows user-level autostart via HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// </summary>
public sealed class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WirelessBatteryMonitor";

    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch (Exception ex)
        {
            LogService.Warn($"Unable to read startup registry key: {ex.Message}");
            return false;
        }
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
                return;

            if (enabled)
            {
                var exePath = GetCurrentExecutablePath();
                if (!string.IsNullOrEmpty(exePath))
                {
                    key.SetValue(ValueName, $"\"{exePath}\" --minimized", RegistryValueKind.String);
                }
            }
            else
            {
                if (key.GetValue(ValueName) is not null)
                {
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error($"Failed to update Windows autostart setting ({enabled}): {ex.Message}");
        }
    }

    /// <summary>
    /// Ensures that if autostart is enabled, the registry path points to the current EXE location
    /// (useful after moving or upgrading the application).
    /// </summary>
    public void SyncIfEnabled(bool shouldBeEnabled)
    {
        if (shouldBeEnabled)
        {
            SetEnabled(true);
        }
        else if (IsEnabled())
        {
            SetEnabled(false);
        }
    }

    private static string GetCurrentExecutablePath()
    {
        var path = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            return path;

        using var proc = Process.GetCurrentProcess();
        return proc.MainModule?.FileName ?? string.Empty;
    }
}
