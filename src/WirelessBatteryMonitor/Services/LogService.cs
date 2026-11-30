using System.IO;

namespace WirelessBatteryMonitor.Services;

public static class LogService
{
    private static readonly object Sync = new();
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WirelessBatteryMonitor",
        "logs",
        "app.log");

    private const long MaxLogSizeBytes = 1024 * 1024; // 1 MB

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERR ", message);

    private static void Write(string level, string message)
    {
        try
        {
            lock (Sync)
            {
                var dir = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxLogSizeBytes)
                {
                    var backup = LogPath + ".old";
                    File.Move(LogPath, backup, overwrite: true);
                }

                var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(LogPath, line);
            }
        }
        catch
        {
            // Never crash on logging failure.
        }
    }
}
