using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Authentication;
using System.Text.Json;

using WirelessBatteryMonitor.Localization;

namespace WirelessBatteryMonitor.Services;

public sealed record UpdateReleaseInfo(
    Version Version,
    string TagName,
    string Title,
    string ReleaseNotes,
    string ReleasePageUrl,
    string? InstallerDownloadUrl,
    string? InstallerFileName,
    long InstallerSizeBytes);

public readonly record struct UpdateDownloadProgress(double Percent, double DownloadedMb, double TotalMb);

public static class UpdateVersionParser
{
    public static bool TryParseTag(string? tagName, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tagName))
            return false;

        var clean = tagName.Trim();
        if (clean.StartsWith('v') || clean.StartsWith('V'))
            clean = clean[1..];

        // Strip pre-release suffix like "-beta.1"
        int dashIdx = clean.IndexOf('-');
        if (dashIdx > 0)
            clean = clean[..dashIdx];

        if (!Version.TryParse(clean, out var parsed) || parsed is null)
            return false;

        // Normalize to 3 components (Major.Minor.Build)
        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build));
        return true;
    }

    public static bool IsNewer(Version remote, Version current)
    {
        var r = new Version(Math.Max(0, remote.Major), Math.Max(0, remote.Minor), Math.Max(0, remote.Build));
        var c = new Version(Math.Max(0, current.Major), Math.Max(0, current.Minor), Math.Max(0, current.Build));
        return r > c;
    }
}

/// <summary>
/// Checks GitHub Releases for newer versions and downloads/launches the Windows installer in-app.
/// </summary>
public sealed class UpdateService : IDisposable
{
    /// <summary>
    /// GitHub repository ("owner/repo") checked for new releases.
    /// Updated automatically when published to GitHub.
    /// </summary>
    public const string DefaultGitHubRepository = "alimon05000/WirelessBatteryMonitor";

    private readonly HttpClient _http;
    private readonly string _repository;
    private bool _disposed;

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 2, 0);
            return new Version(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));
        }
    }

    public static string CurrentVersionDisplay => $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_repository) && _repository.Contains('/');

    public string RepositoryUrl => IsConfigured ? $"https://github.com/{_repository}" : string.Empty;

    public UpdateService(string? repositoryOverride = null, HttpClient? customClient = null)
    {
        _repository = string.IsNullOrWhiteSpace(repositoryOverride) ? DefaultGitHubRepository : repositoryOverride.Trim();
        _http = customClient ?? CreateResilientHttpClient(TimeSpan.FromSeconds(25));
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WirelessBatteryMonitor", CurrentVersion.ToString(3)));
        }
    }

    private static HttpClient CreateResilientHttpClient(TimeSpan timeout)
    {
        // Force TLS 1.2 to avoid TLS 1.3 ML-KEM/post-quantum ClientHello handshake drops on strict networks/routers.
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12
            }
        };

        return new HttpClient(handler)
        {
            Timeout = timeout,
            DefaultRequestVersion = new Version(1, 1)
        };
    }

    public async Task<(UpdateReleaseInfo? Release, string StatusMessage, bool HasUpdate)> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        if (!IsConfigured)
            return (null, UiText.Get("Репозиторий GitHub для обновлений не задан."), false);

        try
        {
            string url = $"https://api.github.com/repos/{_repository}/releases/latest";
            HttpResponseMessage? resp = null;
            Exception? lastEx = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                    resp = await _http.SendAsync(req, ct);
                    break;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (attempt < 2)
                {
                    lastEx = ex;
                    await Task.Delay(700 * (attempt + 1), ct);
                }
            }

            if (resp is null)
                throw lastEx ?? new HttpRequestException(UiText.Get("Не удалось подключиться к GitHub."));

            using (resp)
            {
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                    return (null, UiText.Get("На GitHub пока нет опубликованных релизов."), false);

                if (!resp.IsSuccessStatusCode)
                    return (null, UiText.Format("Не удалось проверить обновления (HTTP {0}).", (int)resp.StatusCode), false);

                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                var root = doc.RootElement;

                string tag = root.TryGetProperty("tag_name", out var tProp) ? tProp.GetString() ?? "" : "";
                if (!UpdateVersionParser.TryParseTag(tag, out var remoteVersion))
                    return (null, UiText.Get("Не удалось распознать версию последнего релиза."), false);

                if (!UpdateVersionParser.IsNewer(remoteVersion, CurrentVersion))
                    return (null, UiText.Format("Установлена актуальная версия ({0}).", CurrentVersionDisplay), false);

                string title = root.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? tag : tag;
                string notes = root.TryGetProperty("body", out var bProp) ? bProp.GetString() ?? "" : "";
                string htmlUrl = root.TryGetProperty("html_url", out var hProp) ? hProp.GetString() ?? $"{RepositoryUrl}/releases/latest" : $"{RepositoryUrl}/releases/latest";

                string? setupUrl = null;
                string? setupName = null;
                long setupSize = 0;

                if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
                {
                    // Prefer Inno Setup installer asset (WirelessBatteryMonitor-Setup-*.exe)
                    foreach (var asset in assetsProp.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                        string dl = asset.TryGetProperty("browser_download_url", out var ad) ? ad.GetString() ?? "" : "";
                        long sz = asset.TryGetProperty("size", out var asz) ? asz.GetInt64() : 0;

                        if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase) &&
                            name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(dl))
                        {
                            setupUrl = dl;
                            setupName = name;
                            setupSize = sz;
                            break;
                        }
                    }
                }

                var release = new UpdateReleaseInfo(
                    remoteVersion,
                    tag,
                    title,
                    UiText.SelectReleaseNotes(notes.Trim()),
                    htmlUrl,
                    setupUrl,
                    setupName,
                    setupSize);

                return (release, UiText.Format("Доступна новая версия v{0}", remoteVersion.ToString(3)), true);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogService.Warn($"Update check failed: {ex.Message}");
            return (null, UiText.Get("Нет соединения с GitHub для проверки обновлений."), false);
        }
    }

    /// <summary>
    /// Downloads the release installer to %TEMP%, validates the PE header, and starts silent in-place upgrade.
    /// </summary>
    public async Task<(bool LaunchedInstaller, string Message)> DownloadAndLaunchInstallerAsync(
        UpdateReleaseInfo release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.InstallerDownloadUrl))
        {
            OpenUrlInBrowser(release.ReleasePageUrl);
            return (false, UiText.Get("Открыта страница релиза в браузере."));
        }

        string safeFileName = string.IsNullOrWhiteSpace(release.InstallerFileName)
            ? $"WirelessBatteryMonitor-Setup-{release.Version.ToString(3)}.exe"
            : Path.GetFileName(release.InstallerFileName);

        string tempPath = Path.Combine(Path.GetTempPath(), safeFileName);

        try
        {
            using var downloadClient = CreateResilientHttpClient(TimeSpan.FromMinutes(10));
            downloadClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WirelessBatteryMonitor", CurrentVersion.ToString(3)));

            using var resp = await downloadClient.GetAsync(release.InstallerDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            long totalBytes = resp.Content.Headers.ContentLength ?? release.InstallerSizeBytes;
            await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long downloaded = 0;
                int read;
                long lastReportTick = 0;

                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;

                    long tick = Environment.TickCount64;
                    if (tick - lastReportTick >= 80 || (totalBytes > 0 && downloaded >= totalBytes))
                    {
                        lastReportTick = tick;
                        double pct = totalBytes > 0 ? Math.Clamp((double)downloaded / totalBytes * 100.0, 0, 100) : 0;
                        progress?.Report(new UpdateDownloadProgress(
                            pct,
                            downloaded / (1024.0 * 1024.0),
                            totalBytes / (1024.0 * 1024.0)));
                    }
                }
            }

            // Basic PE executable validation ("MZ" header & sane size)
            var fi = new FileInfo(tempPath);
            if (!fi.Exists || fi.Length < 1024 * 1024)
                return (false, UiText.Get("Загруженный файл установщика повреждён."));

            byte[] header = new byte[2];
            using (var checkFs = File.OpenRead(tempPath))
            {
                if (checkFs.Read(header, 0, 2) != 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                    return (false, UiText.Get("Загруженный файл не является корректным установщиком Windows."));
            }

            // Launch Inno Setup installer in silent upgrade mode; it closes the app, updates files preserving settings, and restarts it!
            Process.Start(new ProcessStartInfo
            {
                FileName = tempPath,
                Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
                UseShellExecute = true
            });

            return (true, UiText.Get("Установщик обновления запущен..."));
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            return (false, UiText.Get("Загрузка обновления отменена."));
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempPath);
            LogService.Error($"Update download failed: {ex.Message}");
            return (false, UiText.Format("Ошибка загрузки обновления: {0}", ex.Message));
        }
    }

    public static void OpenUrlInBrowser(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch { }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }
}
