using WirelessBatteryMonitor.Localization;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WirelessBatteryMonitor.Services.PcRgb;

public sealed record OpenRgbInstallInfo(
    bool IsInstalled,
    bool IsRunning,
    string? ExePath,
    string Version,
    bool IsManagedLocalCopy);

/// <summary>
/// Auto-detects, downloads (official Windows x64 OpenRGB portable), and launches the OpenRGB SDK background engine
/// so users on ANY motherboard, RAM, GPU, or ARGB hub get 1-click full PC RGB control.
/// </summary>
public sealed class OpenRgbEngineManager
{
    private const string CodebergReleasesApi = "https://codeberg.org/api/v1/repos/OpenRGB/OpenRGB/releases?limit=5";
    private const string OfficialReleasesPageUrl = "https://openrgb.org/releases.html";
    private const string FallbackOpenRgbZipUrl = "https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.1/OpenRGB_1.1_Windows_64_8e16de2.zip";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(3),
        DefaultRequestHeaders = { { "User-Agent", "WirelessBatteryMonitor-PcRgb/1.10" } }
    };

    private int? _launchedProcessId;

    public static string ManagedInstallRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WirelessBatteryMonitor",
        "Tools",
        "OpenRGB");

    public OpenRgbInstallInfo DetectInstallation()
    {
        string? runningExe = TryFindRunningOpenRgbExe();
        bool isRunning = runningExe is not null || Process.GetProcessesByName("OpenRGB").Length > 0;

        string? exePath = runningExe ?? FindInstalledExePath();
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return new OpenRgbInstallInfo(
                IsInstalled: false,
                IsRunning: isRunning,
                ExePath: null,
                Version: string.Empty,
                IsManagedLocalCopy: false);
        }

        string version = ReadExeVersion(exePath);
        bool isManaged = exePath.StartsWith(ManagedInstallRoot, StringComparison.OrdinalIgnoreCase);

        return new OpenRgbInstallInfo(
            IsInstalled: true,
            IsRunning: isRunning,
            ExePath: exePath,
            Version: version,
            IsManagedLocalCopy: isManaged);
    }

    public async Task<(bool Success, string Message, string? ExePath)> DownloadAndInstallOfficialAsync(
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            progress?.Report(UiText.Get("Ищем актуальный официальный релиз OpenRGB (Windows x64)..."));
            (string zipUrl, string releaseLabel) = await ResolveLatestWindows64ZipUrlAsync(ct).ConfigureAwait(false);

            progress?.Report(UiText.Format("Скачиваем {0}...", releaseLabel));
            string tempZip = Path.Combine(Path.GetTempPath(), $"wbm_openrgb_{Guid.NewGuid():N}.zip");
            string stagingDir = Path.Combine(Path.GetTempPath(), $"wbm_openrgb_extract_{Guid.NewGuid():N}");

            try
            {
                using (var resp = await Http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    long totalBytes = resp.Content.Headers.ContentLength ?? -1;
                    await using var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await using var fileStream = File.Create(tempZip);

                    var buffer = new byte[81920];
                    long downloaded = 0;
                    int lastPercent = -1;
                    int read;
                    while ((read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        downloaded += read;
                        if (totalBytes > 0)
                        {
                            int pct = (int)Math.Clamp(downloaded * 100 / totalBytes, 0, 100);
                            if (pct != lastPercent && (pct % 5 == 0 || pct == 100))
                            {
                                lastPercent = pct;
                                progress?.Report(UiText.Format("Скачивание {0}: {1}% ({2:F1} МБ)...", releaseLabel, pct, downloaded / 1024.0 / 1024.0));
                            }
                        }
                    }
                }

                progress?.Report(UiText.Get("Распаковываем универсальный движок OpenRGB..."));
                Directory.CreateDirectory(stagingDir);
                ZipFile.ExtractToDirectory(tempZip, stagingDir, overwriteFiles: true);

                string? extractedExe = Directory.GetFiles(stagingDir, "OpenRGB.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (string.IsNullOrWhiteSpace(extractedExe))
                    return (false, UiText.Get("В скачанном архиве не найден OpenRGB.exe."), null);

                string sourceRoot = Path.GetDirectoryName(extractedExe)!;
                Directory.CreateDirectory(ManagedInstallRoot);
                CopyDirectoryOverwrite(sourceRoot, ManagedInstallRoot);

                string targetExe = Path.Combine(ManagedInstallRoot, "OpenRGB.exe");
                if (!File.Exists(targetExe))
                    return (false, UiText.Get("Не удалось скопировать OpenRGB.exe в локальный каталог."), null);

                progress?.Report(UiText.Format("Готово! {0} установлен.", releaseLabel));
                return (true, UiText.Format("{0} успешно установлен.", releaseLabel), targetExe);
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
            }
        }
        catch (OperationCanceledException)
        {
            return (false, UiText.Get("Установка OpenRGB отменена."), null);
        }
        catch (Exception ex)
        {
            LogService.Warn($"OpenRGB download/install error: {ex.Message}");
            return (false, UiText.Format("Не удалось скачать OpenRGB: {0}", ex.Message), null);
        }
    }

    public (bool Started, string Message) LaunchSdkServer(int port = OpenRgbSdkClient.DefaultPort, bool runAsAdmin = true)
    {
        var info = DetectInstallation();
        if (!info.IsInstalled || string.IsNullOrWhiteSpace(info.ExePath))
            return (false, UiText.Get("OpenRGB ещё не установлен."));

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = info.ExePath,
                Arguments = $"--server --server-port {port} --startminimized --noautoconnect",
                WorkingDirectory = Path.GetDirectoryName(info.ExePath) ?? ManagedInstallRoot,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Minimized
            };

            if (runAsAdmin)
                psi.Verb = "runas";

            var proc = Process.Start(psi);
            if (proc is not null)
                _launchedProcessId = proc.Id;

            return (true, runAsAdmin
                ? UiText.Get("Движок OpenRGB запущен с правами администратора (полный доступ к плате, кулерам, ОЗУ и видеокарте).")
                : UiText.Get("Движок OpenRGB запущен в фоне."));
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // User declined UAC prompt — retry without elevation so USB HID controllers still work!
            if (runAsAdmin)
                return LaunchSdkServer(port, runAsAdmin: false);

            return (false, UiText.Get("Запуск OpenRGB отменён пользователем."));
        }
        catch (Exception ex)
        {
            LogService.Warn($"Failed to start OpenRGB server: {ex.Message}");
            return (false, UiText.Format("Ошибка запуска OpenRGB: {0}", ex.Message));
        }
    }

    public bool OpenOpenRgbWindow()
    {
        var info = DetectInstallation();
        if (!info.IsInstalled || string.IsNullOrWhiteSpace(info.ExePath))
            return false;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = info.ExePath,
                WorkingDirectory = Path.GetDirectoryName(info.ExePath) ?? ManagedInstallRoot,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void StopManagedProcessIfLaunchedByUs()
    {
        if (!_launchedProcessId.HasValue) return;
        try
        {
            using var proc = Process.GetProcessById(_launchedProcessId.Value);
            if (!proc.HasExited && proc.ProcessName.Equals("OpenRGB", StringComparison.OrdinalIgnoreCase))
            {
                proc.CloseMainWindow();
                if (!proc.WaitForExit(1500))
                    proc.Kill(entireProcessTree: false);
            }
        }
        catch { }
        finally
        {
            _launchedProcessId = null;
        }
    }

    private static async Task<(string Url, string Label)> ResolveLatestWindows64ZipUrlAsync(CancellationToken ct)
    {
        try
        {
            string json = await Http.GetStringAsync(CodebergReleasesApi, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var rel in doc.RootElement.EnumerateArray())
                {
                    if (rel.TryGetProperty("prerelease", out var pre) && pre.GetBoolean())
                        continue;

                    string name = rel.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "OpenRGB" : "OpenRGB";
                    if (!rel.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var asset in assets.EnumerateArray())
                    {
                        string assetName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? string.Empty : string.Empty;
                        string dlUrl = asset.TryGetProperty("browser_download_url", out var urlEl) ? urlEl.GetString() ?? string.Empty : string.Empty;
                        if (assetName.Contains("Windows_64", StringComparison.OrdinalIgnoreCase) &&
                            assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                            dlUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        {
                            return (dlUrl, name);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"OpenRGB Codeberg API lookup warning: {ex.Message}");
        }

        try
        {
            string html = await Http.GetStringAsync(OfficialReleasesPageUrl, ct).ConfigureAwait(false);
            var m = Regex.Match(html, @"https://[^""'<>]+OpenRGB[^""'<>]+Windows_64[^""'<>]+\.zip", RegexOptions.IgnoreCase);
            if (m.Success)
                return (m.Value, "OpenRGB Windows x64");
        }
        catch { }

        return (FallbackOpenRgbZipUrl, "OpenRGB 1.1 (Windows x64)");
    }

    private static string? TryFindRunningOpenRgbExe()
    {
        try
        {
            foreach (var proc in Process.GetProcessesByName("OpenRGB"))
            {
                try
                {
                    string? path = proc.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                        return path;
                }
                catch
                {
                    // Elevated OpenRGB process — MainModule may throw AccessDenied from non-elevated app; fall through to path search
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch { }

        return null;
    }

    private static string? FindInstalledExePath()
    {
        string managedExe = Path.Combine(ManagedInstallRoot, "OpenRGB.exe");
        if (File.Exists(managedExe))
            return managedExe;

        string[] candidateDirs =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenRGB"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "OpenRGB"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenRGB"),
            @"C:\OpenRGB",
            @"D:\OpenRGB",
            @"E:\OpenRGB"
        ];

        foreach (string dir in candidateDirs)
        {
            try
            {
                string direct = Path.Combine(dir, "OpenRGB.exe");
                if (File.Exists(direct))
                    return direct;
            }
            catch { }
        }

        // Check Windows Uninstall registry entries for custom install locations
        string[] uninstallRoots =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        ];

        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (string root in uninstallRoots)
            {
                try
                {
                    using var key = hive.OpenSubKey(root);
                    if (key is null) continue;
                    foreach (string subName in key.GetSubKeyNames())
                    {
                        using var sub = key.OpenSubKey(subName);
                        string? display = sub?.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(display) || !display.Contains("OpenRGB", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string? installLoc = sub?.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(installLoc))
                        {
                            string exe = Path.Combine(installLoc.Trim('"'), "OpenRGB.exe");
                            if (File.Exists(exe))
                                return exe;
                        }
                    }
                }
                catch { }
            }
        }

        return null;
    }

    private static string ReadExeVersion(string exePath)
    {
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(exePath);
            string pv = (vi.ProductVersion ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(pv) && pv != "0.0.0.0")
                return pv;
            string fv = (vi.FileVersion ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(fv) && fv != "0.0.0.0")
                return fv;
        }
        catch { }

        return string.Empty;
    }

    private static void CopyDirectoryOverwrite(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string dst = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, dst, overwrite: true);
        }
        foreach (string sub in Directory.GetDirectories(sourceDir))
        {
            string dstSub = Path.Combine(destDir, Path.GetFileName(sub));
            CopyDirectoryOverwrite(sub, dstSub);
        }
    }
}
