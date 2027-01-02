using WirelessBatteryMonitor.Localization;
using System.Diagnostics;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.Customization;

namespace WirelessBatteryMonitor.ViewModels;

public sealed class WindowsCustomizationViewModel : ObservableObject
{
    private readonly WindhawkCustomizationService _service;
    private readonly Dispatcher _dispatcher;

    private WindhawkInstallInfo _installInfo = new();
    private bool _isBusy;
    private string _statusMessage = string.Empty;
    private bool _isStatusError;
    private bool _isWindowsDarkMode = true;
    private int _activeModsCount;

    // 1. Taskbar Styler
    private bool _taskbarInstalled;
    private bool _taskbarEnabled;
    private ThemeChoiceItem _selectedTaskbarTheme = WindowsCustomizationCatalog.TaskbarThemes[0];

    // 2. Start Menu Styler
    private bool _startMenuInstalled;
    private bool _startMenuEnabled;
    private ThemeChoiceItem _selectedStartMenuTheme = WindowsCustomizationCatalog.StartMenuThemes[0];

    // 3. Notification Center Styler
    private bool _notificationInstalled;
    private bool _notificationEnabled;
    private ThemeChoiceItem _selectedNotificationTheme = WindowsCustomizationCatalog.NotificationCenterThemes[0];
    private ThemeChoiceItem _selectedNotificationBackdrop = WindowsCustomizationCatalog.NotificationGlassBackdrops[1]; // Glass

    // 4. Taskbar Dock Animation
    private bool _dockInstalled;
    private bool _dockEnabled;
    private ThemeChoiceItem _selectedDockCurve = WindowsCustomizationCatalog.DockAnimationCurves[0];
    private int _dockMaxScale = 130;
    private int _dockEffectRadius = 100;
    private int _dockSpacingFactor = 50;
    private ThemeChoiceItem _selectedDockExcludeMode = WindowsCustomizationCatalog.DockExcludeSystemModes[0]; // 3 = apps only
    private int _dockLerpSpeed = 60;
    private bool _dockDisableBounce;

    // 5. File Explorer Styler
    private bool _fileExplorerInstalled;
    private bool _fileExplorerEnabled;
    private ThemeChoiceItem _selectedFileExplorerTheme = WindowsCustomizationCatalog.FileExplorerThemes[0];
    private ThemeChoiceItem _selectedFileExplorerBackdrop = WindowsCustomizationCatalog.FileExplorerBackdropEffects[0]; // acrylicblur

    public IReadOnlyList<ThemeChoiceItem> TaskbarThemes => WindowsCustomizationCatalog.TaskbarThemes;
    public IReadOnlyList<ThemeChoiceItem> StartMenuThemes => WindowsCustomizationCatalog.StartMenuThemes;
    public IReadOnlyList<ThemeChoiceItem> NotificationThemes => WindowsCustomizationCatalog.NotificationCenterThemes;
    public IReadOnlyList<ThemeChoiceItem> NotificationBackdrops => WindowsCustomizationCatalog.NotificationGlassBackdrops;
    public IReadOnlyList<ThemeChoiceItem> DockCurves => WindowsCustomizationCatalog.DockAnimationCurves;
    public IReadOnlyList<ThemeChoiceItem> DockExcludeModes => WindowsCustomizationCatalog.DockExcludeSystemModes;
    public IReadOnlyList<ThemeChoiceItem> FileExplorerThemes => WindowsCustomizationCatalog.FileExplorerThemes;
    public IReadOnlyList<ThemeChoiceItem> FileExplorerBackdrops => WindowsCustomizationCatalog.FileExplorerBackdropEffects;

    public bool IsWindhawkInstalled => _installInfo.IsInstalled;
    public bool IsWindhawkMissing => !_installInfo.IsInstalled;
    public bool IsWindhawkRunning => _installInfo.IsInstalled && _installInfo.IsServiceRunning;
    public string WindhawkBadgeText => !_installInfo.IsInstalled
        ? UiText.Get("Windhawk не установлен")
        : (_installInfo.IsServiceRunning
            ? UiText.Format("Windhawk {0} активен", (_installInfo.Version.Length > 0 ? "v" + _installInfo.Version : "")).Trim()
            : UiText.Format("Windhawk {0} остановлен", (_installInfo.Version.Length > 0 ? "v" + _installInfo.Version : "")).Trim());

    public string WindhawkPathSummary => !_installInfo.IsInstalled
        ? UiText.Get("Для применения XAML-стилей Windows 11 требуется официальный движок Windhawk (бесплатный, с открытым кодом). Установка занимает 1 клик.")
        : UiText.Format("Папка: {0}  •  Режим: {1}  •  Активно модов: {2} из 5", _installInfo.InstallRoot, (_installInfo.IsPortable ? UiText.Get("Portable (без UAC)") : UiText.Get("Системный сервис")), _activeModsCount);

    public int ActiveModsCount
    {
        get => _activeModsCount;
        private set
        {
            if (SetProperty(ref _activeModsCount, value))
            {
                OnPropertyChanged(nameof(HasActiveModsBadge));
                OnPropertyChanged(nameof(ActiveModsBadgeText));
                OnPropertyChanged(nameof(WindhawkPathSummary));
            }
        }
    }

    public bool HasActiveModsBadge => _activeModsCount > 0;
    public string ActiveModsBadgeText => $"{_activeModsCount}/5";

    public bool ShowLightModeWarning => !_isWindowsDarkMode;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                OnPropertyChanged(nameof(IsNotBusy));
        }
    }

    public bool IsNotBusy => !_isBusy;

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
                OnPropertyChanged(nameof(HasStatusMessage));
        }
    }

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(_statusMessage);

    public bool IsStatusError
    {
        get => _isStatusError;
        private set => SetProperty(ref _isStatusError, value);
    }

    // === 1. Taskbar Styler ===
    public bool TaskbarInstalled { get => _taskbarInstalled; private set { if (SetProperty(ref _taskbarInstalled, value)) OnPropertyChanged(nameof(TaskbarStatusBadge)); } }
    public bool TaskbarEnabled { get => _taskbarEnabled; set { if (SetProperty(ref _taskbarEnabled, value)) OnPropertyChanged(nameof(TaskbarStatusBadge)); } }
    public string TaskbarStatusBadge => FormatModBadge(_taskbarInstalled, _taskbarEnabled);
    public ThemeChoiceItem SelectedTaskbarTheme { get => _selectedTaskbarTheme; set => SetProperty(ref _selectedTaskbarTheme, value); }
    public string TaskbarGuideUrl => WindowsCustomizationCatalog.GetDescriptor(WindowsCustomizationCatalog.TaskbarStylerId).GuideUrl;

    // === 2. Start Menu Styler ===
    public bool StartMenuInstalled { get => _startMenuInstalled; private set { if (SetProperty(ref _startMenuInstalled, value)) OnPropertyChanged(nameof(StartMenuStatusBadge)); } }
    public bool StartMenuEnabled { get => _startMenuEnabled; set { if (SetProperty(ref _startMenuEnabled, value)) OnPropertyChanged(nameof(StartMenuStatusBadge)); } }
    public string StartMenuStatusBadge => FormatModBadge(_startMenuInstalled, _startMenuEnabled);
    public ThemeChoiceItem SelectedStartMenuTheme { get => _selectedStartMenuTheme; set => SetProperty(ref _selectedStartMenuTheme, value); }
    public string StartMenuGuideUrl => WindowsCustomizationCatalog.GetDescriptor(WindowsCustomizationCatalog.StartMenuStylerId).GuideUrl;

    // === 3. Notification Center Styler ===
    public bool NotificationInstalled { get => _notificationInstalled; private set { if (SetProperty(ref _notificationInstalled, value)) OnPropertyChanged(nameof(NotificationStatusBadge)); } }
    public bool NotificationEnabled { get => _notificationEnabled; set { if (SetProperty(ref _notificationEnabled, value)) OnPropertyChanged(nameof(NotificationStatusBadge)); } }
    public string NotificationStatusBadge => FormatModBadge(_notificationInstalled, _notificationEnabled);
    public ThemeChoiceItem SelectedNotificationTheme
    {
        get => _selectedNotificationTheme;
        set
        {
            if (SetProperty(ref _selectedNotificationTheme, value))
                OnPropertyChanged(nameof(IsNotificationWindowGlassSelected));
        }
    }
    public bool IsNotificationWindowGlassSelected =>
        _selectedNotificationTheme.Value.StartsWith("WindowGlass", StringComparison.OrdinalIgnoreCase);
    public ThemeChoiceItem SelectedNotificationBackdrop { get => _selectedNotificationBackdrop; set => SetProperty(ref _selectedNotificationBackdrop, value); }
    public string NotificationGuideUrl => WindowsCustomizationCatalog.GetDescriptor(WindowsCustomizationCatalog.NotificationCenterStylerId).GuideUrl;

    // === 4. Taskbar Dock Animation ===
    public bool DockInstalled { get => _dockInstalled; private set { if (SetProperty(ref _dockInstalled, value)) OnPropertyChanged(nameof(DockStatusBadge)); } }
    public bool DockEnabled { get => _dockEnabled; set { if (SetProperty(ref _dockEnabled, value)) OnPropertyChanged(nameof(DockStatusBadge)); } }
    public string DockStatusBadge => FormatModBadge(_dockInstalled, _dockEnabled);
    public ThemeChoiceItem SelectedDockCurve { get => _selectedDockCurve; set => SetProperty(ref _selectedDockCurve, value); }
    public int DockMaxScale
    {
        get => _dockMaxScale;
        set
        {
            int clamped = Math.Clamp(value, 110, 180);
            if (SetProperty(ref _dockMaxScale, clamped))
                OnPropertyChanged(nameof(DockMaxScaleText));
        }
    }
    public string DockMaxScaleText => $"{_dockMaxScale}%";
    public int DockEffectRadius
    {
        get => _dockEffectRadius;
        set
        {
            int clamped = Math.Clamp(value, 60, 180);
            if (SetProperty(ref _dockEffectRadius, clamped))
                OnPropertyChanged(nameof(DockEffectRadiusText));
        }
    }
    public string DockEffectRadiusText => $"{_dockEffectRadius} px";
    public int DockSpacingFactor
    {
        get => _dockSpacingFactor;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _dockSpacingFactor, clamped))
                OnPropertyChanged(nameof(DockSpacingFactorText));
        }
    }
    public string DockSpacingFactorText => $"{_dockSpacingFactor}%";
    public ThemeChoiceItem SelectedDockExcludeMode { get => _selectedDockExcludeMode; set => SetProperty(ref _selectedDockExcludeMode, value); }
    public int DockLerpSpeed
    {
        get => _dockLerpSpeed;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _dockLerpSpeed, clamped))
                OnPropertyChanged(nameof(DockLerpSpeedText));
        }
    }
    public string DockLerpSpeedText => _dockLerpSpeed == 0 ? UiText.Get("Мгновенно") : $"{_dockLerpSpeed}";
    public bool DockDisableBounce { get => _dockDisableBounce; set => SetProperty(ref _dockDisableBounce, value); }
    public string DockGuideUrl => WindowsCustomizationCatalog.GetDescriptor(WindowsCustomizationCatalog.TaskbarDockAnimationId).GuideUrl;

    // === 5. File Explorer Styler ===
    public bool FileExplorerInstalled { get => _fileExplorerInstalled; private set { if (SetProperty(ref _fileExplorerInstalled, value)) OnPropertyChanged(nameof(FileExplorerStatusBadge)); } }
    public bool FileExplorerEnabled { get => _fileExplorerEnabled; set { if (SetProperty(ref _fileExplorerEnabled, value)) OnPropertyChanged(nameof(FileExplorerStatusBadge)); } }
    public string FileExplorerStatusBadge => FormatModBadge(_fileExplorerInstalled, _fileExplorerEnabled);
    public ThemeChoiceItem SelectedFileExplorerTheme { get => _selectedFileExplorerTheme; set => SetProperty(ref _selectedFileExplorerTheme, value); }
    public ThemeChoiceItem SelectedFileExplorerBackdrop { get => _selectedFileExplorerBackdrop; set => SetProperty(ref _selectedFileExplorerBackdrop, value); }
    public string FileExplorerGuideUrl => WindowsCustomizationCatalog.GetDescriptor(WindowsCustomizationCatalog.FileExplorerStylerId).GuideUrl;

    // === Commands ===
    public RelayCommand RefreshStatusCommand { get; }
    public RelayCommand InstallWindhawkCommand { get; }
    public RelayCommand OpenWindhawkCommand { get; }
    public RelayCommand RestartExplorerCommand { get; }
    public RelayCommand EnableWindowsDarkModeCommand { get; }
    public RelayCommand ApplyLiquidGlassPackCommand { get; }
    public RelayCommand ApplyAllChangesCommand { get; }
    public RelayCommand DisableAllModsCommand { get; }
    public RelayCommand ApplyTaskbarCommand { get; }
    public RelayCommand ApplyStartMenuCommand { get; }
    public RelayCommand ApplyNotificationCommand { get; }
    public RelayCommand ApplyDockAnimationCommand { get; }
    public RelayCommand ApplyFileExplorerCommand { get; }
    public RelayCommand OpenGuideUrlCommand { get; }

    public WindowsCustomizationViewModel(WindhawkCustomizationService service, Dispatcher dispatcher)
    {
        _service = service;
        _dispatcher = dispatcher;

        RefreshStatusCommand = new RelayCommand(() => RefreshStatusAsync());
        InstallWindhawkCommand = new RelayCommand(async () => await InstallWindhawkAsync());
        OpenWindhawkCommand = new RelayCommand(() => WindhawkCustomizationService.LaunchWindhawkUi(_installInfo));
        RestartExplorerCommand = new RelayCommand(async () => await RestartExplorerAsync());
        EnableWindowsDarkModeCommand = new RelayCommand(() =>
        {
            if (WindhawkCustomizationService.EnableWindowsDarkMode())
            {
                _isWindowsDarkMode = true;
                OnPropertyChanged(nameof(ShowLightModeWarning));
                SetFeedback(UiText.Get("Тёмная тема Windows 11 включена — LiquidGlass 2 будет выглядеть идеально."), isError: false);
            }
            else
            {
                SetFeedback(UiText.Get("Не удалось переключить тему Windows автоматически. Включите тёмный режим в Параметрах Windows."), isError: true);
            }
        });

        ApplyLiquidGlassPackCommand = new RelayCommand(async () => await ApplyRecommendedLiquidGlassPackAsync());
        ApplyAllChangesCommand = new RelayCommand(async () => await ApplyAllCurrentSelectionsAsync());
        DisableAllModsCommand = new RelayCommand(async () => await DisableAllModsAsync());

        ApplyTaskbarCommand = new RelayCommand(async () => await ApplySingleModAsync(BuildTaskbarOperation(enableOverride: true)));
        ApplyStartMenuCommand = new RelayCommand(async () => await ApplySingleModAsync(BuildStartMenuOperation(enableOverride: true)));
        ApplyNotificationCommand = new RelayCommand(async () => await ApplySingleModAsync(BuildNotificationOperation(enableOverride: true)));
        ApplyDockAnimationCommand = new RelayCommand(async () => await ApplySingleModAsync(BuildDockAnimationOperation(enableOverride: true)));
        ApplyFileExplorerCommand = new RelayCommand(async () => await ApplySingleModAsync(BuildFileExplorerOperation(enableOverride: true)));

        OpenGuideUrlCommand = new RelayCommand(param =>
        {
            if (param is string url && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
            }
        });

        RefreshStatusAsync();
    }

    public void RefreshStatusAsync()
    {
        _ = Task.Run(() =>
        {
            var info = _service.DetectInstallation();
            var states = _service.ReadInstalledMods(info);
            bool isDark = WindhawkCustomizationService.IsWindowsDarkMode();

            _dispatcher.BeginInvoke(() => ApplyDetectedSnapshot(info, states, isDark));
        });
    }

    private void ApplyDetectedSnapshot(
        WindhawkInstallInfo info,
        Dictionary<string, InstalledWindhawkModState> states,
        bool isDarkMode)
    {
        _installInfo = info;
        _isWindowsDarkMode = isDarkMode;

        OnPropertyChanged(nameof(IsWindhawkInstalled));
        OnPropertyChanged(nameof(IsWindhawkMissing));
        OnPropertyChanged(nameof(IsWindhawkRunning));
        OnPropertyChanged(nameof(WindhawkBadgeText));
        OnPropertyChanged(nameof(WindhawkPathSummary));
        OnPropertyChanged(nameof(ShowLightModeWarning));

        int active = 0;

        if (states.TryGetValue(WindowsCustomizationCatalog.TaskbarStylerId, out var tb))
        {
            TaskbarInstalled = tb.IsInstalled;
            TaskbarEnabled = tb.IsEnabled;
            if (tb.IsEnabled) active++;
            if (tb.IsInstalled && tb.StringSettings.TryGetValue("theme", out var tbTheme))
                SelectedTaskbarTheme = MatchThemeChoice(TaskbarThemes, tbTheme, TaskbarThemes[0]);
        }

        if (states.TryGetValue(WindowsCustomizationCatalog.StartMenuStylerId, out var sm))
        {
            StartMenuInstalled = sm.IsInstalled;
            StartMenuEnabled = sm.IsEnabled;
            if (sm.IsEnabled) active++;
            if (sm.IsInstalled && sm.StringSettings.TryGetValue("theme", out var smTheme))
                SelectedStartMenuTheme = MatchThemeChoice(StartMenuThemes, smTheme, StartMenuThemes[0]);
        }

        if (states.TryGetValue(WindowsCustomizationCatalog.NotificationCenterStylerId, out var nc))
        {
            NotificationInstalled = nc.IsInstalled;
            NotificationEnabled = nc.IsEnabled;
            if (nc.IsEnabled) active++;
            if (nc.IsInstalled)
            {
                if (nc.StringSettings.TryGetValue("theme", out var ncTheme))
                    SelectedNotificationTheme = MatchThemeChoice(NotificationThemes, ncTheme, NotificationThemes[0]);
                if (nc.StringSettings.TryGetValue("styleConstants[0]", out var sc0))
                    SelectedNotificationBackdrop = MatchThemeChoice(NotificationBackdrops, sc0, NotificationBackdrops[0]);
            }
        }

        if (states.TryGetValue(WindowsCustomizationCatalog.TaskbarDockAnimationId, out var dock))
        {
            DockInstalled = dock.IsInstalled;
            DockEnabled = dock.IsEnabled;
            if (dock.IsEnabled) active++;
            if (dock.IsInstalled)
            {
                if (dock.IntSettings.TryGetValue("AnimationType", out int curve))
                    SelectedDockCurve = MatchThemeChoice(DockCurves, curve.ToString(), DockCurves[0]);
                if (dock.IntSettings.TryGetValue("MaxScale", out int ms)) DockMaxScale = ms;
                if (dock.IntSettings.TryGetValue("EffectRadius", out int er)) DockEffectRadius = er;
                if (dock.IntSettings.TryGetValue("SpacingFactor", out int sf)) DockSpacingFactor = sf;
                if (dock.IntSettings.TryGetValue("ExcludeSystemButtonsMode", out int ex))
                    SelectedDockExcludeMode = MatchThemeChoice(DockExcludeModes, ex.ToString(), DockExcludeModes[0]);
                if (dock.IntSettings.TryGetValue("LerpSpeed", out int ls)) DockLerpSpeed = ls;
                if (dock.IntSettings.TryGetValue("DisableBounce", out int db)) DockDisableBounce = db != 0;
            }
        }

        if (states.TryGetValue(WindowsCustomizationCatalog.FileExplorerStylerId, out var fe))
        {
            FileExplorerInstalled = fe.IsInstalled;
            FileExplorerEnabled = fe.IsEnabled;
            if (fe.IsEnabled) active++;
            if (fe.IsInstalled)
            {
                if (fe.StringSettings.TryGetValue("theme", out var feTheme))
                    SelectedFileExplorerTheme = MatchThemeChoice(FileExplorerThemes, feTheme, FileExplorerThemes[0]);
                if (fe.StringSettings.TryGetValue("backgroundTranslucentEffect", out var bgFx))
                    SelectedFileExplorerBackdrop = MatchThemeChoice(FileExplorerBackdrops, bgFx, FileExplorerBackdrops[0]);
            }
        }

        ActiveModsCount = active;
    }

    private async Task ApplyRecommendedLiquidGlassPackAsync()
    {
        if (IsBusy) return;

        // Reflect recommended Liquid Glass selections immediately in UI controls
        TaskbarEnabled = true;
        SelectedTaskbarTheme = MatchThemeChoice(TaskbarThemes, "LiquidGlass2", TaskbarThemes[0]);
        StartMenuEnabled = true;
        SelectedStartMenuTheme = MatchThemeChoice(StartMenuThemes, "LiquidGlass2", StartMenuThemes[0]);
        NotificationEnabled = true;
        SelectedNotificationTheme = MatchThemeChoice(NotificationThemes, "WindowGlass", NotificationThemes[0]);
        SelectedNotificationBackdrop = MatchThemeChoice(NotificationBackdrops, "Background=$Glass", NotificationBackdrops[1]);
        DockEnabled = true;
        SelectedDockCurve = DockCurves[0];
        DockMaxScale = 130;
        DockEffectRadius = 100;
        DockSpacingFactor = 50;
        SelectedDockExcludeMode = DockExcludeModes[0]; // 3 = apps only
        DockLerpSpeed = 60;
        DockDisableBounce = false;
        FileExplorerEnabled = true;
        SelectedFileExplorerTheme = MatchThemeChoice(FileExplorerThemes, "LiquidGlass", FileExplorerThemes[0]);
        SelectedFileExplorerBackdrop = MatchThemeChoice(FileExplorerBackdrops, "acrylicblur", FileExplorerBackdrops[0]);

        var ops = WindhawkStorageHelper.BuildRecommendedLiquidGlassPreset();
        await ExecuteApplyOperationsAsync(ops);
    }

    private async Task ApplyAllCurrentSelectionsAsync()
    {
        if (IsBusy) return;
        var ops = new List<WindhawkModOperation>
        {
            BuildTaskbarOperation(),
            BuildStartMenuOperation(),
            BuildNotificationOperation(),
            BuildDockAnimationOperation(),
            BuildFileExplorerOperation()
        };
        await ExecuteApplyOperationsAsync(ops);
    }

    private async Task DisableAllModsAsync()
    {
        if (IsBusy) return;
        var ops = WindowsCustomizationCatalog.AllMods.Select(m => new WindhawkModOperation
        {
            ModId = m.ModId,
            Enable = false,
            UpdateSettings = false
        }).ToList();

        await ExecuteApplyOperationsAsync(ops);
    }

    private async Task ApplySingleModAsync(WindhawkModOperation op)
    {
        if (IsBusy) return;
        await ExecuteApplyOperationsAsync([op]);
    }

    private async Task ExecuteApplyOperationsAsync(IReadOnlyList<WindhawkModOperation> ops)
    {
        IsBusy = true;
        IsStatusError = false;
        StatusMessage = UiText.Get("Подготовка модулей...");

        try
        {
            // Refresh install info synchronously before applying in case user just installed Windhawk
            _installInfo = await Task.Run(() => _service.DetectInstallation());
            var progress = new Progress<string>(msg => _dispatcher.BeginInvoke(() => StatusMessage = msg));
            var result = await _service.ApplyOperationsAsync(_installInfo, ops, restartExplorerAfter: false, progress);

            SetFeedback(result.Message, isError: !result.Success);
            RefreshStatusAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task InstallWindhawkAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        IsStatusError = false;
        try
        {
            var progress = new Progress<string>(msg => _dispatcher.BeginInvoke(() => StatusMessage = msg));
            var (ok, msg) = await _service.DownloadAndInstallWindhawkAsync(progress);
            SetFeedback(msg, isError: !ok);
            RefreshStatusAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RestartExplorerAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusMessage = UiText.Get("Перезапуск Проводника Windows...");
        try
        {
            await Task.Run(WindhawkCustomizationService.RestartExplorerGracefully);
            SetFeedback(UiText.Get("Проводник Windows перезапущен — все визуальные стили обновлены."), isError: false);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private WindhawkModOperation BuildTaskbarOperation(bool? enableOverride = null)
    {
        bool enable = enableOverride ?? TaskbarEnabled;
        return new WindhawkModOperation
        {
            ModId = WindowsCustomizationCatalog.TaskbarStylerId,
            Enable = enable,
            UpdateSettings = true,
            StringSettings = { ["theme"] = SelectedTaskbarTheme.Value }
        };
    }

    private WindhawkModOperation BuildStartMenuOperation(bool? enableOverride = null)
    {
        bool enable = enableOverride ?? StartMenuEnabled;
        return new WindhawkModOperation
        {
            ModId = WindowsCustomizationCatalog.StartMenuStylerId,
            Enable = enable,
            UpdateSettings = true,
            StringSettings = { ["theme"] = SelectedStartMenuTheme.Value }
        };
    }

    private WindhawkModOperation BuildNotificationOperation(bool? enableOverride = null)
    {
        bool enable = enableOverride ?? NotificationEnabled;
        var op = new WindhawkModOperation
        {
            ModId = WindowsCustomizationCatalog.NotificationCenterStylerId,
            Enable = enable,
            UpdateSettings = true,
            StringSettings = { ["theme"] = SelectedNotificationTheme.Value }
        };
        if (IsNotificationWindowGlassSelected && !string.IsNullOrWhiteSpace(SelectedNotificationBackdrop.Value))
        {
            op.StringSettings["styleConstants[0]"] = SelectedNotificationBackdrop.Value;
        }
        return op;
    }

    private WindhawkModOperation BuildDockAnimationOperation(bool? enableOverride = null)
    {
        bool enable = enableOverride ?? DockEnabled;
        int curve = int.TryParse(SelectedDockCurve.Value, out int c) ? c : 0;
        int exclude = int.TryParse(SelectedDockExcludeMode.Value, out int e) ? e : 3;

        return new WindhawkModOperation
        {
            ModId = WindowsCustomizationCatalog.TaskbarDockAnimationId,
            Enable = enable,
            UpdateSettings = true,
            IntSettings =
            {
                ["AnimationType"] = curve,
                ["MaxScale"] = DockMaxScale,
                ["EffectRadius"] = DockEffectRadius,
                ["SpacingFactor"] = DockSpacingFactor,
                ["BounceDelay"] = 500,
                ["FocusDuration"] = 150,
                ["MirrorForTopTaskbar"] = 0,
                ["DisableVerticalBounce"] = 0,
                ["TaskbarLabelsMode"] = 0,
                ["ExcludeSystemButtonsMode"] = exclude,
                ["LerpSpeed"] = DockLerpSpeed,
                ["DisableBounce"] = DockDisableBounce ? 1 : 0
            }
        };
    }

    private WindhawkModOperation BuildFileExplorerOperation(bool? enableOverride = null)
    {
        bool enable = enableOverride ?? FileExplorerEnabled;
        return new WindhawkModOperation
        {
            ModId = WindowsCustomizationCatalog.FileExplorerStylerId,
            Enable = enable,
            UpdateSettings = true,
            StringSettings =
            {
                ["theme"] = SelectedFileExplorerTheme.Value,
                ["backgroundTranslucentEffect"] = SelectedFileExplorerBackdrop.Value,
                ["backgroundTranslucentEffectRegion"] = ""
            }
        };
    }

    private void SetFeedback(string message, bool isError)
    {
        IsStatusError = isError;
        StatusMessage = message;
    }

    private static string FormatModBadge(bool installed, bool enabled) =>
        enabled ? UiText.Get("Активен") : (installed ? UiText.Get("Отключён") : UiText.Get("Не установлен"));

    private static ThemeChoiceItem MatchThemeChoice(IReadOnlyList<ThemeChoiceItem> list, string? value, ThemeChoiceItem fallback)
    {
        if (value is null) return fallback;
        foreach (var item in list)
        {
            if (string.Equals(item.Value, value, StringComparison.OrdinalIgnoreCase))
                return item;
        }
        return fallback;
    }
}
