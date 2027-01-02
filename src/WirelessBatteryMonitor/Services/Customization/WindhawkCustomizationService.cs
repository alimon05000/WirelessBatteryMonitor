using WirelessBatteryMonitor.Localization;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Customization;

/// <summary>
/// Full native bridge to Ramen Software's Windhawk engine for Windows 11 customization:
/// - Automatically detects standard (HKLM/ProgramData) or portable Windhawk installations anywhere on disk
/// - Downloads official precompiled x64 mod DLLs + .wh.cpp sources directly from mods.windhawk.net
/// - Applies all mod installs/toggles/themes atomically with monotonic SettingsChangeTime hot-reload
/// - Uses clean single-prompt self-elevation (--apply-windhawk-plan) when HKLM admin write is required
/// - Provides 1-click official Windhawk installer download when Windhawk is not yet present on the PC
/// </summary>
public sealed class WindhawkCustomizationService
{
    private const string CatalogUrl = "https://mods.windhawk.net/catalog.json";
    private const string ModsBaseUrl = "https://mods.windhawk.net/mods/";
    private const string WindhawkLatestReleaseApi = "https://api.github.com/repos/ramensoftware/windhawk/releases/latest";

    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private Dictionary<string, CatalogModMetadata>? _cachedCatalog;
    private DateTimeOffset _catalogFetchedAt;

    private sealed record CatalogModMetadata(string Version, string Include, string Exclude, string Architecture);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Windhawk/1.7.3");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    public static bool IsRunningAsAdministrator()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Detects Windhawk installation (installed anywhere like C:\Program Files\Windhawk or D:\Windhawk, or portable).
    /// Zero elevation required!
    /// </summary>
    public WindhawkInstallInfo DetectInstallation()
    {
        string? installRoot = null;
        string version = string.Empty;

        // 1. Check Windhawk Windows Service ImagePath (fast, authoritative for standard installs)
        try
        {
            using var svcKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Windhawk");
            var imagePath = svcKey?.GetValue("ImagePath") as string;
            if (!string.IsNullOrWhiteSpace(imagePath))
            {
                string exePath = ExtractExePathFromCommandLine(imagePath);
                if (File.Exists(exePath))
                    installRoot = Path.GetDirectoryName(exePath);
            }
        }
        catch { }

        // 2. Check Uninstall registry entries (also yields DisplayVersion)
        foreach (var uninstallPath in new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        })
        {
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey(uninstallPath);
                if (root is null) continue;
                foreach (var subName in root.GetSubKeyNames())
                {
                    using var sub = root.OpenSubKey(subName);
                    var displayName = sub?.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(displayName) || !displayName.Contains("Windhawk", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var loc = sub?.GetValue("InstallLocation") as string;
                    var uninst = sub?.GetValue("UninstallString") as string;
                    if (string.IsNullOrWhiteSpace(installRoot))
                    {
                        if (!string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc))
                            installRoot = loc.TrimEnd('\\');
                        else if (!string.IsNullOrWhiteSpace(uninst))
                        {
                            string uExe = ExtractExePathFromCommandLine(uninst);
                            if (File.Exists(uExe))
                                installRoot = Path.GetDirectoryName(uExe);
                        }
                    }

                    var dispVer = sub?.GetValue("DisplayVersion") as string;
                    if (!string.IsNullOrWhiteSpace(dispVer))
                        version = dispVer.Trim();
                    else if (displayName.Contains('v'))
                    {
                        int idx = displayName.IndexOf('v');
                        if (idx >= 0 && idx + 1 < displayName.Length)
                            version = displayName[(idx + 1)..].Trim();
                    }
                }
            }
            catch { }
        }

        // 3. Check running windhawk.exe process (catches portable Windhawk in any custom folder!)
        bool isRunning = false;
        try
        {
            var procs = Process.GetProcessesByName("windhawk");
            isRunning = procs.Length > 0;
            foreach (var p in procs)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(installRoot))
                    {
                        string? fn = p.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(fn) && File.Exists(fn))
                            installRoot = Path.GetDirectoryName(fn);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }

        // 4. Common fallback locations
        if (string.IsNullOrWhiteSpace(installRoot))
        {
            string[] candidates =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windhawk"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windhawk"),
                @"D:\Windhawk",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Windhawk")
            ];
            foreach (var c in candidates)
            {
                if (File.Exists(Path.Combine(c, "windhawk.exe")))
                {
                    installRoot = c;
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(installRoot))
        {
            return new WindhawkInstallInfo { IsInstalled = false };
        }

        string exeFull = Path.Combine(installRoot, "windhawk.exe");
        if (!File.Exists(exeFull))
        {
            return new WindhawkInstallInfo { IsInstalled = false };
        }

        if (string.IsNullOrWhiteSpace(version))
        {
            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(exeFull);
                if (!string.IsNullOrWhiteSpace(fvi.ProductVersion))
                    version = fvi.ProductVersion.Split('+')[0].Trim();
            }
            catch { }
        }

        string iniPath = Path.Combine(installRoot, "windhawk.ini");
        string? iniText = File.Exists(iniPath) ? File.ReadAllText(iniPath) : null;
        var parsedIni = WindhawkStorageHelper.ParseWindhawkIni(iniText, installRoot);

        return new WindhawkInstallInfo
        {
            IsInstalled = true,
            IsPortable = parsedIni.Portable,
            IsServiceRunning = isRunning,
            InstallRoot = installRoot,
            ExecutablePath = exeFull,
            AppDataPath = parsedIni.AppDataPath,
            RegistryRoot = parsedIni.RegistryRoot,
            Version = version
        };
    }

    /// <summary>
    /// Reads live installed status, enabled toggle, and all active settings for our 5 managed Windhawk mods.
    /// Zero elevation required!
    /// </summary>
    public Dictionary<string, InstalledWindhawkModState> ReadInstalledMods(WindhawkInstallInfo info)
    {
        var map = new Dictionary<string, InstalledWindhawkModState>(StringComparer.OrdinalIgnoreCase);
        if (!info.IsInstalled)
            return map;

        foreach (var desc in WindowsCustomizationCatalog.AllMods)
        {
            map[desc.ModId] = ReadSingleModState(info, desc.ModId);
        }

        return map;
    }

    private static InstalledWindhawkModState ReadSingleModState(WindhawkInstallInfo info, string modId)
    {
        var strSettings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var intSettings = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string libFile = string.Empty;
        string version = string.Empty;
        bool disabled = true;

        if (info.IsPortable)
        {
            string iniPath = Path.Combine(info.AppDataPath, "Engine", "Mods", $"{modId}.ini");
            if (File.Exists(iniPath))
            {
                try
                {
                    string text = File.ReadAllText(iniPath);
                    var modSec = WindhawkStorageHelper.ReadIniSection(text, "Mod");
                    modSec.TryGetValue("LibraryFileName", out libFile!);
                    libFile ??= string.Empty;
                    modSec.TryGetValue("Version", out version!);
                    version ??= string.Empty;
                    disabled = modSec.TryGetValue("Disabled", out var dStr) && int.TryParse(dStr, out int dv) && dv != 0;

                    var setSec = WindhawkStorageHelper.ReadIniSection(text, "Settings");
                    foreach (var kv in setSec)
                    {
                        strSettings[kv.Key] = kv.Value;
                        if (int.TryParse(kv.Value, out int iv))
                            intSettings[kv.Key] = iv;
                    }
                }
                catch { }
            }
        }
        else
        {
            try
            {
                var (hive, baseSubKey) = WindhawkStorageHelper.SplitRegistryRoot(info.RegistryRoot);
                using var rootHive = OpenHive(hive);
                string modKeyPath = $@"{baseSubKey}\Engine\Mods\{modId}";
                using var modKey = rootHive.OpenSubKey(modKeyPath);
                if (modKey is not null)
                {
                    libFile = modKey.GetValue("LibraryFileName") as string ?? string.Empty;
                    version = modKey.GetValue("Version") as string ?? string.Empty;
                    disabled = modKey.GetValue("Disabled") is int dInt && dInt != 0;

                    using var setKey = modKey.OpenSubKey("Settings");
                    if (setKey is not null)
                    {
                        foreach (var valName in setKey.GetValueNames())
                        {
                            object? raw = setKey.GetValue(valName);
                            if (raw is string s)
                                strSettings[valName] = s;
                            else if (raw is int i)
                                intSettings[valName] = i;
                        }
                    }
                }
            }
            catch { }
        }

        bool dllPresent = !string.IsNullOrWhiteSpace(libFile) &&
                          File.Exists(Path.Combine(info.AppDataPath, "Engine", "Mods", "64", libFile));

        return new InstalledWindhawkModState
        {
            ModId = modId,
            IsInstalled = dllPresent,
            IsEnabled = dllPresent && !disabled,
            InstalledVersion = version,
            LibraryFileName = libFile,
            StringSettings = strSettings,
            IntSettings = intSettings
        };
    }

    /// <summary>
    /// Downloads any missing official precompiled mod DLLs in user mode, then executes the complete
    /// multi-mod apply plan atomically (directly in portable/elevated mode, or via 1 single clean UAC prompt).
    /// </summary>
    public async Task<WindhawkApplyResult> ApplyOperationsAsync(
        WindhawkInstallInfo info,
        IReadOnlyList<WindhawkModOperation> operations,
        bool restartExplorerAfter = false,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!info.IsInstalled)
        {
            return new WindhawkApplyResult
            {
                Success = false,
                Message = UiText.Get("Windhawk не установлен. Нажмите «Установить Windhawk» выше.")
            };
        }

        if (operations.Count == 0)
        {
            return new WindhawkApplyResult { Success = true, Message = UiText.Get("Изменений нет.") };
        }

        var currentStates = ReadInstalledMods(info);
        string stagingDir = Path.Combine(Path.GetTempPath(), $"wbm_wh_{Guid.NewGuid():N}");
        string planPath = Path.Combine(stagingDir, "plan.json");
        string resultPath = planPath + ".result.json";

        try
        {
            Directory.CreateDirectory(stagingDir);

            // Check if any enabled mod needs its precompiled DLL downloaded first
            bool needsDownload = operations.Any(op =>
                op.Enable && (!currentStates.TryGetValue(op.ModId, out var st) || !st.IsInstalled));

            Dictionary<string, CatalogModMetadata>? catalog = null;
            if (needsDownload)
            {
                progress?.Report(UiText.Get("Получение актуальных версий из каталога Windhawk..."));
                catalog = await TryFetchCatalogAsync(cancellationToken);
            }

            var preparedOps = new List<WindhawkModOperation>(operations.Count);

            foreach (var rawOp in operations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var desc = WindowsCustomizationCatalog.GetDescriptor(rawOp.ModId);
                currentStates.TryGetValue(rawOp.ModId, out var existing);

                var op = new WindhawkModOperation
                {
                    ModId = rawOp.ModId,
                    Enable = rawOp.Enable,
                    Uninstall = rawOp.Uninstall,
                    Version = !string.IsNullOrWhiteSpace(rawOp.Version) ? rawOp.Version : desc.FallbackVersion,
                    Include = !string.IsNullOrWhiteSpace(rawOp.Include) ? rawOp.Include : desc.DefaultInclude,
                    Exclude = rawOp.Exclude ?? desc.DefaultExclude,
                    Architecture = !string.IsNullOrWhiteSpace(rawOp.Architecture) ? rawOp.Architecture : desc.DefaultArchitecture,
                    UpdateSettings = rawOp.UpdateSettings,
                    StringSettings = new Dictionary<string, string>(rawOp.StringSettings, StringComparer.OrdinalIgnoreCase),
                    IntSettings = new Dictionary<string, int>(rawOp.IntSettings, StringComparer.OrdinalIgnoreCase)
                };

                // Skip disabling a mod that was never installed
                if (!op.Enable && (existing is null || !existing.IsInstalled))
                    continue;

                // Download precompiled x64 DLL + source if enabling a not-yet-installed mod
                if (op.Enable && (existing is null || !existing.IsInstalled))
                {
                    if (catalog is not null && catalog.TryGetValue(op.ModId, out var meta))
                    {
                        op.Version = meta.Version;
                        if (!string.IsNullOrWhiteSpace(meta.Include)) op.Include = meta.Include;
                        op.Exclude = meta.Exclude;
                        if (!string.IsNullOrWhiteSpace(meta.Architecture)) op.Architecture = meta.Architecture;
                    }

                    progress?.Report(UiText.Format("Загрузка {0} v{1}...", desc.Title, op.Version));
                    string dllUrl = $"{ModsBaseUrl}{op.ModId}/{op.Version}_64.dll";
                    byte[] dllBytes = await DownloadBytesWithRetryAsync(dllUrl, cancellationToken);
                    if (!WindhawkStorageHelper.IsValidPeDllBytes(dllBytes))
                    {
                        return new WindhawkApplyResult
                        {
                            Success = false,
                            Message = UiText.Format("Не удалось проверить DLL для {0} (повреждённый ответ сервера).", desc.Title)
                        };
                    }

                    string stagedDll = Path.Combine(stagingDir, $"{op.ModId}.dll");
                    await File.WriteAllBytesAsync(stagedDll, dllBytes, cancellationToken);
                    op.StagedDllPath = stagedDll;
                    op.TargetDllFileName = WindhawkStorageHelper.BuildCompiledDllName(
                        op.ModId,
                        op.Version,
                        Random.Shared.Next(100_000, 1_000_000));

                    // Best-effort download of .wh.cpp source so Windhawk UI shows full mod details too
                    try
                    {
                        string srcUrl = $"{ModsBaseUrl}{op.ModId}/{op.Version}.wh.cpp";
                        string srcText = await SharedHttp.GetStringAsync(srcUrl, cancellationToken);
                        if (!string.IsNullOrWhiteSpace(srcText))
                        {
                            string stagedSrc = Path.Combine(stagingDir, $"{op.ModId}.wh.cpp");
                            await File.WriteAllTextAsync(stagedSrc, srcText, new UTF8Encoding(false), cancellationToken);
                            op.StagedSourcePath = stagedSrc;
                        }
                    }
                    catch
                    {
                        // Source file is optional; compiled DLL + registry config is all Windhawk Engine needs.
                    }
                }

                preparedOps.Add(op);
            }

            if (preparedOps.Count == 0)
            {
                return new WindhawkApplyResult
                {
                    Success = true,
                    AppliedCount = 0,
                    Message = UiText.Get("Все выбранные модули уже отключены.")
                };
            }

            var plan = new WindhawkApplyPlan
            {
                IsPortable = info.IsPortable,
                InstallRoot = info.InstallRoot,
                ExecutablePath = info.ExecutablePath,
                AppDataPath = info.AppDataPath,
                RegistryRoot = info.RegistryRoot,
                RestartExplorerAfter = restartExplorerAfter,
                Operations = preparedOps
            };

            // Direct execution when Portable mode or already Administrator; otherwise 1 single clean UAC self-elevation!
            if (info.IsPortable || IsRunningAsAdministrator())
            {
                progress?.Report(UiText.Get("Применение настроек в движок Windhawk..."));
                return await Task.Run(() => ExecutePlan(plan), cancellationToken);
            }

            await File.WriteAllTextAsync(planPath, JsonSerializer.Serialize(plan, JsonOptions), Encoding.UTF8, cancellationToken);
            progress?.Report(UiText.Get("Подтвердите запрос администратора (UAC) для применения настроек Windhawk..."));

            string? selfExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(selfExe) || !File.Exists(selfExe))
            {
                return new WindhawkApplyResult
                {
                    Success = false,
                    Message = UiText.Get("Не удалось определить путь к исполняемому файлу приложения.")
                };
            }

            try
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = selfExe,
                    Arguments = $"--apply-windhawk-plan \"{planPath}\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                });

                if (proc is null)
                {
                    return new WindhawkApplyResult
                    {
                        Success = false,
                        Message = UiText.Get("Не удалось запустить процесс применения настроек.")
                    };
                }

                await proc.WaitForExitAsync(cancellationToken);

                if (File.Exists(resultPath))
                {
                    string resJson = await File.ReadAllTextAsync(resultPath, Encoding.UTF8, cancellationToken);
                    var res = JsonSerializer.Deserialize<WindhawkApplyResult>(resJson, JsonOptions);
                    if (res is not null)
                        return res;
                }

                return proc.ExitCode == 0
                    ? new WindhawkApplyResult { Success = true, AppliedCount = preparedOps.Count, Message = UiText.Get("Настройки применены.") }
                    : new WindhawkApplyResult { Success = false, Message = UiText.Format("Ошибка применения (код {0}).", proc.ExitCode) };
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return new WindhawkApplyResult
                {
                    Success = false,
                    Message = UiText.Get("Отменено пользователем (запрос прав администратора UAC был отклонён).")
                };
            }
        }
        catch (OperationCanceledException)
        {
            return new WindhawkApplyResult { Success = false, Message = UiText.Get("Операция отменена.") };
        }
        catch (Exception ex)
        {
            LogService.Error($"Windhawk apply error: {ex}");
            return new WindhawkApplyResult
            {
                Success = false,
                Message = UiText.Format("Ошибка: {0}", ex.Message)
            };
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingDir))
                    Directory.Delete(stagingDir, recursive: true);
            }
            catch { }
        }
    }

    /// <summary>
    /// Entry point invoked by elevated helper instance (--apply-windhawk-plan "&lt;plan.json&gt;").
    /// Runs atomically with zero UI, writes result JSON next to plan file, and returns exit code.
    /// </summary>
    public static int ExecutePlanFileElevated(string planPath)
    {
        string resultPath = planPath + ".result.json";
        WindhawkApplyResult result;
        try
        {
            if (!File.Exists(planPath))
            {
                result = new WindhawkApplyResult { Success = false, Message = UiText.Get("Файл плана не найден.") };
            }
            else
            {
                string json = File.ReadAllText(planPath, Encoding.UTF8);
                var plan = JsonSerializer.Deserialize<WindhawkApplyPlan>(json, JsonOptions);
                result = plan is not null
                    ? ExecutePlan(plan)
                    : new WindhawkApplyResult { Success = false, Message = UiText.Get("Некорректный формат плана.") };
            }
        }
        catch (Exception ex)
        {
            result = new WindhawkApplyResult { Success = false, Message = UiText.Format("Ошибка применения: {0}", ex.Message) };
        }

        try
        {
            File.WriteAllText(resultPath, JsonSerializer.Serialize(result, JsonOptions), Encoding.UTF8);
        }
        catch { }

        return result.Success ? 0 : 1;
    }

    /// <summary>
    /// Executes a prepared WindhawkApplyPlan directly against Engine\Mods\64, ModsSource, and Registry/INI.
    /// Stamps monotonic SettingsChangeTime so Windhawk Engine hot-reloads changes immediately!
    /// </summary>
    public static WindhawkApplyResult ExecutePlan(WindhawkApplyPlan plan)
    {
        var result = new WindhawkApplyResult();
        try
        {
            string mods64Dir = Path.Combine(plan.AppDataPath, "Engine", "Mods", "64");
            string modsSourceDir = Path.Combine(plan.AppDataPath, "ModsSource");
            Directory.CreateDirectory(mods64Dir);
            Directory.CreateDirectory(modsSourceDir);

            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            foreach (var op in plan.Operations)
            {
                // 1. Copy newly downloaded compiled DLL + clean superseded old DLLs for this mod
                if (!string.IsNullOrWhiteSpace(op.StagedDllPath) &&
                    !string.IsNullOrWhiteSpace(op.TargetDllFileName) &&
                    File.Exists(op.StagedDllPath))
                {
                    string destDll = Path.Combine(mods64Dir, op.TargetDllFileName);
                    File.Copy(op.StagedDllPath, destDll, overwrite: true);

                    // Clean up older DLL files for this mod ID (skip any currently loaded/locked by explorer)
                    try
                    {
                        foreach (var oldFile in Directory.GetFiles(mods64Dir, $"{op.ModId}_*.dll"))
                        {
                            if (!Path.GetFileName(oldFile).Equals(op.TargetDllFileName, StringComparison.OrdinalIgnoreCase))
                            {
                                try { File.Delete(oldFile); } catch { }
                            }
                        }
                    }
                    catch { }
                }

                // 2. Copy official .wh.cpp source into ModsSource for Windhawk UI consistency
                if (!string.IsNullOrWhiteSpace(op.StagedSourcePath) && File.Exists(op.StagedSourcePath))
                {
                    try
                    {
                        File.Copy(op.StagedSourcePath, Path.Combine(modsSourceDir, $"{op.ModId}.wh.cpp"), overwrite: true);
                    }
                    catch { }
                }

                // 3. Write mod config & settings to Portable INI or HKLM Registry + monotonic SettingsChangeTime
                if (plan.IsPortable)
                    ApplyModToPortableIni(plan, op, nowMs);
                else
                    ApplyModToRegistry(plan, op, nowMs);

                result.AppliedCount++;
            }

            // 4. Mirror version/disabled status in userprofile.json (best-effort so Windhawk UI matches immediately)
            TrySyncUserProfileJson(plan);

            // 5. Ensure Windhawk engine/service is running so newly enabled mods take effect right away
            if (plan.Operations.Any(o => o.Enable))
            {
                EnsureWindhawkRunning(plan);
            }

            if (plan.RestartExplorerAfter)
            {
                RestartExplorerGracefully();
            }

            result.Success = true;
            result.Message = result.AppliedCount == 1
                ? UiText.Get("Настройки модуля успешно применены в Windhawk!")
                : UiText.Format("Успешно применено модулей: {0}. Эффекты активны!", result.AppliedCount);
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = UiText.Format("Ошибка записи настроек Windhawk: {0}", ex.Message);
        }

        return result;
    }

    private static void ApplyModToRegistry(WindhawkApplyPlan plan, WindhawkModOperation op, long nowMs)
    {
        var (hive, baseSubKey) = WindhawkStorageHelper.SplitRegistryRoot(plan.RegistryRoot);
        using var rootHive = OpenHive(hive);
        string modKeyPath = $@"{baseSubKey}\Engine\Mods\{op.ModId}";

        using var modKey = rootHive.CreateSubKey(modKeyPath, writable: true)
            ?? throw new InvalidOperationException(UiText.Format("Не удалось открыть ключ реестра {0}.", modKeyPath));

        if (!string.IsNullOrWhiteSpace(op.TargetDllFileName))
        {
            modKey.SetValue("LibraryFileName", op.TargetDllFileName, RegistryValueKind.String);
            modKey.SetValue("Include", op.Include ?? string.Empty, RegistryValueKind.String);
            modKey.SetValue("Exclude", op.Exclude ?? string.Empty, RegistryValueKind.String);
            modKey.SetValue("IncludeCustom", string.Empty, RegistryValueKind.String);
            modKey.SetValue("ExcludeCustom", string.Empty, RegistryValueKind.String);
            modKey.SetValue("IncludeExcludeCustomOnly", 0, RegistryValueKind.DWord);
            modKey.SetValue("PatternsMatchCriticalSystemProcesses", 0, RegistryValueKind.DWord);
            modKey.SetValue("LoggingEnabled", 0, RegistryValueKind.DWord);
            modKey.SetValue("DebugLoggingEnabled", 0, RegistryValueKind.DWord);
            modKey.SetValue("Architecture", op.Architecture ?? "x86-64", RegistryValueKind.String);
            modKey.SetValue("Version", op.Version ?? string.Empty, RegistryValueKind.String);
        }

        modKey.SetValue("Disabled", op.Enable ? 0 : 1, RegistryValueKind.DWord);

        if (op.UpdateSettings)
        {
            // Recreate Settings subkey cleanly so stale theme/styleConstants values never linger
            try { modKey.DeleteSubKeyTree("Settings", throwOnMissingSubKey: false); } catch { }
            using var settingsKey = modKey.CreateSubKey("Settings", writable: true);
            if (settingsKey is not null)
            {
                foreach (var kv in op.StringSettings)
                    settingsKey.SetValue(kv.Key, kv.Value ?? string.Empty, RegistryValueKind.String);
                foreach (var kv in op.IntSettings)
                    settingsKey.SetValue(kv.Key, kv.Value, RegistryValueKind.DWord);
            }

            int? prevStamp = modKey.GetValue("SettingsChangeTime") is int p ? p : null;
            int nextStamp = WindhawkStorageHelper.ComputeNextSettingsChangeTime(nowMs, prevStamp);
            modKey.SetValue("SettingsChangeTime", nextStamp, RegistryValueKind.DWord);
        }
    }

    private static void ApplyModToPortableIni(WindhawkApplyPlan plan, WindhawkModOperation op, long nowMs)
    {
        string modsDir = Path.Combine(plan.AppDataPath, "Engine", "Mods");
        Directory.CreateDirectory(modsDir);
        string iniPath = Path.Combine(modsDir, $"{op.ModId}.ini");

        string? existingText = File.Exists(iniPath) ? File.ReadAllText(iniPath) : null;
        var modSec = WindhawkStorageHelper.ReadIniSection(existingText, "Mod");
        var setSec = op.UpdateSettings
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : WindhawkStorageHelper.ReadIniSection(existingText, "Settings");

        if (!string.IsNullOrWhiteSpace(op.TargetDllFileName))
        {
            modSec["LibraryFileName"] = op.TargetDllFileName;
            modSec["Include"] = op.Include ?? string.Empty;
            modSec["Exclude"] = op.Exclude ?? string.Empty;
            modSec["IncludeCustom"] = string.Empty;
            modSec["ExcludeCustom"] = string.Empty;
            modSec["IncludeExcludeCustomOnly"] = "0";
            modSec["PatternsMatchCriticalSystemProcesses"] = "0";
            modSec["LoggingEnabled"] = "0";
            modSec["DebugLoggingEnabled"] = "0";
            modSec["Architecture"] = op.Architecture ?? "x86-64";
            modSec["Version"] = op.Version ?? string.Empty;
        }

        modSec["Disabled"] = op.Enable ? "0" : "1";

        if (op.UpdateSettings)
        {
            foreach (var kv in op.StringSettings)
                setSec[kv.Key] = kv.Value ?? string.Empty;
            foreach (var kv in op.IntSettings)
                setSec[kv.Key] = kv.Value.ToString();

            int? prevStamp = modSec.TryGetValue("SettingsChangeTime", out var ps) && int.TryParse(ps, out int pi) ? pi : null;
            int nextStamp = WindhawkStorageHelper.ComputeNextSettingsChangeTime(nowMs, prevStamp);
            modSec["SettingsChangeTime"] = nextStamp.ToString();
        }

        string outIni = WindhawkStorageHelper.BuildPortableModIni(modSec, setSec);
        File.WriteAllText(iniPath, outIni, Encoding.UTF8);
    }

    private static void TrySyncUserProfileJson(WindhawkApplyPlan plan)
    {
        try
        {
            string profilePath = Path.Combine(plan.AppDataPath, "userprofile.json");
            if (!File.Exists(profilePath))
                return;

            var root = JsonNode.Parse(File.ReadAllText(profilePath, Encoding.UTF8)) as JsonObject;
            if (root is null) return;

            var modsNode = root["mods"] as JsonObject ?? new JsonObject();
            root["mods"] = modsNode;

            foreach (var op in plan.Operations)
            {
                var entry = modsNode[op.ModId] as JsonObject ?? new JsonObject();
                entry["disabled"] = !op.Enable;
                if (!string.IsNullOrWhiteSpace(op.Version))
                    entry["version"] = op.Version;
                modsNode[op.ModId] = entry;
            }

            File.WriteAllText(profilePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        }
        catch { }
    }

    private static void EnsureWindhawkRunning(WindhawkApplyPlan plan)
    {
        try
        {
            var procs = Process.GetProcessesByName("windhawk");
            bool running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            if (running) return;

            if (!plan.IsPortable)
            {
                using var sc = Process.Start(new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = "start Windhawk",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                sc?.WaitForExit(4000);
            }
            else if (File.Exists(plan.ExecutablePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = plan.ExecutablePath,
                    Arguments = "-tray-only",
                    UseShellExecute = true
                });
            }
        }
        catch { }
    }

    /// <summary>
    /// Downloads and launches the latest official Windhawk installer from GitHub Releases for PCs without Windhawk.
    /// </summary>
    public async Task<(bool Success, string Message)> DownloadAndInstallWindhawkAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            progress?.Report(UiText.Get("Поиск последней официальной версии Windhawk на GitHub..."));
            string json = await SharedHttp.GetStringAsync(WindhawkLatestReleaseApi, cancellationToken);
            using var doc = JsonDocument.Parse(json);

            string? downloadUrl = null;
            string tag = doc.RootElement.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? "" : "";

            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (name.Equals("windhawk_setup.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(downloadUrl))
                return (false, UiText.Get("Не удалось найти установщик windhawk_setup.exe в последнем релизе GitHub."));

            progress?.Report(UiText.Format("Загрузка официального установщика Windhawk {0}...", tag));
            byte[] setupBytes = await DownloadBytesWithRetryAsync(downloadUrl, cancellationToken);
            if (!WindhawkStorageHelper.IsValidPeDllBytes(setupBytes))
                return (false, UiText.Get("Загруженный файл установщика повреждён."));

            string setupPath = Path.Combine(Path.GetTempPath(), $"windhawk_setup_{Guid.NewGuid():N}.exe");
            await File.WriteAllBytesAsync(setupPath, setupBytes, cancellationToken);

            progress?.Report(UiText.Get("Запуск мастера установки Windhawk... После завершения нажмите «Обновить»."));
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = setupPath,
                UseShellExecute = true
            });

            if (proc is not null)
                await proc.WaitForExitAsync(cancellationToken);

            try { File.Delete(setupPath); } catch { }
            return (true, UiText.Get("Установка Windhawk завершена! Теперь можно применить темы Liquid Glass."));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, UiText.Get("Установка Windhawk отменена пользователем."));
        }
        catch (Exception ex)
        {
            return (false, UiText.Format("Не удалось загрузить Windhawk: {0}", ex.Message));
        }
    }

    public static bool IsWindowsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            int sysLight = key?.GetValue("SystemUsesLightTheme") is int s ? s : 1;
            int appLight = key?.GetValue("AppsUseLightTheme") is int a ? a : 1;
            return sysLight == 0 && appLight == 0;
        }
        catch
        {
            return true;
        }
    }

    public static bool EnableWindowsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: true);
            if (key is null) return false;
            key.SetValue("SystemUsesLightTheme", 0, RegistryValueKind.DWord);
            key.SetValue("AppsUseLightTheme", 0, RegistryValueKind.DWord);
            SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, UIntPtr.Zero, "ImmersiveColorSet", 0x0002, 2000, out _);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void RestartExplorerGracefully()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("explorer"))
            {
                try { p.Kill(); p.WaitForExit(2500); } catch { }
                finally { p.Dispose(); }
            }

            // Windows usually auto-restarts explorer.exe; ensure it is running after a short beat
            Thread.Sleep(500);
            var running = Process.GetProcessesByName("explorer");
            bool any = running.Length > 0;
            foreach (var p in running) p.Dispose();
            if (!any)
            {
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", UseShellExecute = true });
            }
        }
        catch { }
    }

    public static void LaunchWindhawkUi(WindhawkInstallInfo info)
    {
        if (!info.IsInstalled || !File.Exists(info.ExecutablePath)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = info.ExecutablePath,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private async Task<Dictionary<string, CatalogModMetadata>?> TryFetchCatalogAsync(CancellationToken ct)
    {
        if (_cachedCatalog is not null && DateTimeOffset.UtcNow - _catalogFetchedAt < TimeSpan.FromMinutes(10))
            return _cachedCatalog;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            string json = await SharedHttp.GetStringAsync(CatalogUrl, timeoutCts.Token);

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("mods", out var modsObj) || modsObj.ValueKind != JsonValueKind.Object)
                return null;

            var dict = new Dictionary<string, CatalogModMetadata>(StringComparer.OrdinalIgnoreCase);
            foreach (var desc in WindowsCustomizationCatalog.AllMods)
            {
                if (!modsObj.TryGetProperty(desc.ModId, out var entry) ||
                    !entry.TryGetProperty("metadata", out var meta))
                {
                    continue;
                }

                string ver = meta.TryGetProperty("version", out var v) ? v.GetString() ?? desc.FallbackVersion : desc.FallbackVersion;
                string inc = ReadPipeArray(meta, "include", desc.DefaultInclude);
                string exc = ReadPipeArray(meta, "exclude", desc.DefaultExclude);
                string arch = ReadPipeArray(meta, "architecture", desc.DefaultArchitecture);
                dict[desc.ModId] = new CatalogModMetadata(ver, inc, exc, arch);
            }

            _cachedCatalog = dict;
            _catalogFetchedAt = DateTimeOffset.UtcNow;
            return dict;
        }
        catch (Exception ex)
        {
            LogService.Warn($"Windhawk catalog fetch fallback: {ex.Message}");
            return null;
        }
    }

    private static string ReadPipeArray(JsonElement meta, string propName, string fallback)
    {
        if (!meta.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return fallback;

        var parts = new List<string>();
        foreach (var item in arr.EnumerateArray())
        {
            var s = item.GetString();
            if (!string.IsNullOrWhiteSpace(s))
                parts.Add(s);
        }
        return parts.Count > 0 ? string.Join('|', parts) : fallback;
    }

    private static async Task<byte[]> DownloadBytesWithRetryAsync(string url, CancellationToken ct)
    {
        Exception? lastError = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                return await SharedHttp.GetByteArrayAsync(url, ct);
            }
            catch (Exception ex) when (attempt < 3 && !ct.IsCancellationRequested)
            {
                lastError = ex;
                await Task.Delay(attempt * 800, ct);
            }
        }

        throw lastError ?? new HttpRequestException($"Failed to download {url}");
    }

    private static RegistryKey OpenHive(string hive) => hive.ToUpperInvariant() switch
    {
        "HKCU" or "HKEY_CURRENT_USER" => RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64),
        _ => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
    };

    private static string ExtractExePathFromCommandLine(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1)
                return trimmed[1..endQuote];
        }

        int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exeIdx > 0 ? trimmed[..(exeIdx + 4)] : trimmed;
    }
}
