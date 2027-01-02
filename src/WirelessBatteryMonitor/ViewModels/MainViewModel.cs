using WirelessBatteryMonitor.Localization;
using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.Tools;
using Color = System.Windows.Media.Color;

namespace WirelessBatteryMonitor.ViewModels;

public sealed class ChoiceItem<T>(string label, T value)
{
    public string Label { get; } = label;
    public T Value { get; } = value;
    public override string ToString() => Label;
}

public sealed class ThemeCardOption : ObservableObject
{
    private bool _isSelected;
    public AppTheme Theme { get; }
    public string Name { get; }
    public string Subtitle { get; }
    public SolidColorBrush BgBrush { get; }
    public SolidColorBrush CardBrush { get; }
    public SolidColorBrush AccentBrush { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public ThemeCardOption(AppTheme theme, string name, string subtitle, string bgHex, string cardHex, string accentHex)
    {
        Theme = theme;
        Name = name;
        Subtitle = subtitle;
        BgBrush = FreezeHex(bgHex);
        CardBrush = FreezeHex(cardHex);
        AccentBrush = FreezeHex(accentHex);
    }

    private static SolidColorBrush FreezeHex(string hex)
    {
        var c = (Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly DeviceMonitorService _monitorService;
    private readonly StartupService _startupService;
    private readonly ThemeService _themeService;
    private readonly NetworkSpeedService? _networkSpeedService;
    private readonly UpdateService? _updateService;
    private readonly NotificationService? _notificationService;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timestampTimer;

    private readonly Dictionary<string, DeviceCardViewModel> _cardCache = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<WirelessDevice> _latestRawDevices = Array.Empty<WirelessDevice>();

    private bool _isSettingsView;
    private bool _isControlView;
    private bool _isAudioView;
    private bool _isNotesView;
    private bool _isWinterView;
    private bool _isPcRgbView;
    private bool _isCustomizationView;
    private string _settingsCategory = "All";
    private bool _isFlyoutAudioTab;
    private bool _isMainWindowVisible;
    private bool _isFlyoutVisible;
    private bool _isRefreshing;
    private bool _isWhatsNewBannerVisible;
    private string _qrHotkeyError = string.Empty;
    private string _noteHotkeyError = string.Empty;
    private string _toggleNotesHotkeyError = string.Empty;
    private bool _isBluetoothEnabled = true;
    private bool _isTaskbarDark = true;
    private int _connectedCount;
    private int _totalKnownCount;
    private int _lowBatteryCount;
    private int _chargingCount;
    private string _taskbarOverflowText = string.Empty;
    private bool _hasTaskbarOverflow;

    // Network speed live display
    private string _downloadSpeedText = UiText.Get("0 КБ/с");
    private string _uploadSpeedText = UiText.Get("0 КБ/с");

    // In-app GitHub Releases updater state
    private UpdateReleaseInfo? _availableUpdate;
    private bool _isUpdateBannerDismissed;
    private bool _isCheckingForUpdates;
    private bool _isDownloadingUpdate;
    private double _updateDownloadProgress;
    private string _updateStatusText = string.Empty;

    public ObservableCollection<DeviceCardViewModel> MainDevices { get; } = new();
    public ObservableCollection<DeviceCardViewModel> FlyoutDevices { get; } = new();
    public ObservableCollection<DeviceCardViewModel> TaskbarDevices { get; } = new();
    public ObservableCollection<DevicePreferenceViewModel> DevicePreferences { get; } = new();

    public IReadOnlyList<ChoiceItem<AppTheme>> ThemeChoices { get; } =
    [
        new(UiText.Get("Системная"), AppTheme.System),
        new(UiText.Get("Apple OLED (Тёмная)"), AppTheme.Dark),
        new(UiText.Get("Apple Светлая"), AppTheme.Light),
        new(UiText.Get("Полночный океан"), AppTheme.MidnightOcean),
        new(UiText.Get("Космический аметист"), AppTheme.NebulaViolet),
        new(UiText.Get("Изумрудный лес"), AppTheme.EmeraldForest),
        new(UiText.Get("Тёплый закат"), AppTheme.SunsetAmber),
        new(UiText.Get("Сакура (светлая)"), AppTheme.SakuraGlass),
        new(UiText.Get("Северный лёд (светлая)"), AppTheme.NordicFrost)
    ];

    public IReadOnlyList<ThemeCardOption> ThemeGallery { get; } =
    [
        new(AppTheme.System, UiText.Get("Системная"), UiText.Get("Авто под Windows"), "#1E222B", "#313745", "#0A84FF"),
        new(AppTheme.Dark, "Apple OLED", UiText.Get("Чёрный · Коралл"), "#000000", "#1C1C1E", "#FF453A"),
        new(AppTheme.Light, UiText.Get("Apple Светлая"), UiText.Get("Чистая белая"), "#F2F2F7", "#FFFFFF", "#FF3B30"),
        new(AppTheme.MidnightOcean, UiText.Get("Полночный океан"), UiText.Get("Сапфир · Синий"), "#060C18", "#101C33", "#0A84FF"),
        new(AppTheme.NebulaViolet, UiText.Get("Аметист"), UiText.Get("Индиго · Неон"), "#0A0714", "#18122B", "#BF5AF2"),
        new(AppTheme.EmeraldForest, UiText.Get("Изумрудный лес"), UiText.Get("Хвоя · Изумруд"), "#05100C", "#0E241C", "#30D158"),
        new(AppTheme.SunsetAmber, UiText.Get("Тёплый закат"), UiText.Get("Графит · Янтарь"), "#120C08", "#241A13", "#FF9F0A"),
        new(AppTheme.SakuraGlass, UiText.Get("Сакура"), UiText.Get("Нежно-розовая"), "#FBF1F5", "#FFFFFF", "#FF2D55"),
        new(AppTheme.NordicFrost, UiText.Get("Северный лёд"), UiText.Get("Арктическая светлая"), "#EDF3F9", "#FFFFFF", "#0284C7")
    ];

    public IReadOnlyList<ChoiceItem<CatCursorVariant>> CatCursorVariantChoices { get; } =
    [
        new(UiText.Get("🐈‍⬛ Чёрный кот (золотые глаза)"), CatCursorVariant.Black),
        new(UiText.Get("🐈 Рыжий полосатый кот"), CatCursorVariant.Orange),
        new(UiText.Get("🤍 Белый кот (голубые глаза)"), CatCursorVariant.White)
    ];

    public IReadOnlyList<ChoiceItem<CatCursorMode>> CatCursorModeChoices { get; } =
    [
        new(UiText.Get("Кот вместо стрелки (микро-точка)"), CatCursorMode.ReplaceArrowWithDot),
        new(UiText.Get("Компаньон рядом с курсором"), CatCursorMode.CompanionNearCursor)
    ];

    public IReadOnlyList<ChoiceItem<TaskbarDisplayMode>> TaskbarDisplayModeChoices { get; } =
    [
        new(UiText.Get("Иконка, имя и %"), TaskbarDisplayMode.IconNamePercent),
        new(UiText.Get("Иконка и %"), TaskbarDisplayMode.IconPercent),
        new(UiText.Get("Компактный (индикатор и %)"), TaskbarDisplayMode.Compact)
    ];

    public IReadOnlyList<ChoiceItem<int>> PollingIntervalChoices { get; } =
    [
        new(UiText.Get("5 секунд"), 5),
        new(UiText.Get("10 секунд"), 10),
        new(UiText.Get("15 секунд"), 15),
        new(UiText.Get("30 секунд"), 30),
        new(UiText.Get("1 минута"), 60),
        new(UiText.Get("2 минуты"), 120),
        new(UiText.Get("5 минут"), 300)
    ];

    public IReadOnlyList<ChoiceItem<int>> LowBatteryThresholdChoices { get; } =
    [
        new("10%", 10),
        new("15%", 15),
        new("20%", 20),
        new("25%", 25),
        new("30%", 30),
        new("40%", 40)
    ];

    public IReadOnlyList<ChoiceItem<NetworkSpeedUnit>> NetworkSpeedUnitChoices { get; } =
    [
        new(UiText.Get("КБ/с · МБ/с"), NetworkSpeedUnit.BytesPerSecond),
        new(UiText.Get("Кбит/с · Мбит/с"), NetworkSpeedUnit.BitsPerSecond)
    ];

    public IReadOnlyList<ChoiceItem<SnowIntensity>> SnowIntensityChoices { get; } =
    [
        new(UiText.Get("Лёгкий снежок"), SnowIntensity.Light),
        new(UiText.Get("Средний снегопад"), SnowIntensity.Medium),
        new(UiText.Get("Настоящая метель"), SnowIntensity.Blizzard)
    ];

    public IReadOnlyList<ChoiceItem<GarlandMode>> GarlandModeChoices { get; } =
    [
        new(UiText.Get("Мерцание огоньков"), GarlandMode.Twinkle),
        new(UiText.Get("Бегущая волна"), GarlandMode.Wave),
        new(UiText.Get("Тёплый золотой свет"), GarlandMode.WarmGlow)
    ];

    public IReadOnlyList<ChoiceItem<SnowplowVehicle>> SnowplowVehicleChoices { get; } =
    [
        new(UiText.Get("Трактор"), SnowplowVehicle.Tractor),
        new(UiText.Get("Ретро-трактор"), SnowplowVehicle.RetroTractor),
        new(UiText.Get("Снегоход"), SnowplowVehicle.Snowmobile),
        new(UiText.Get("Пингвин с лопатой"), SnowplowVehicle.Penguin),
        new(UiText.Get("Своя картинка (фото)"), SnowplowVehicle.CustomImage)
    ];

    public IReadOnlyList<ChoiceItem<WinterWallpaperScene>> WinterWallpaperChoices { get; } =
    [
        new(UiText.Get("Выключены (ваши обои)"), WinterWallpaperScene.None),
        new(UiText.Get("Домик в зимнем лесу"), WinterWallpaperScene.CabinInForest),
        new(UiText.Get("Зимнее крыльцо"), WinterWallpaperScene.WinterPorch)
    ];

    public IReadOnlyList<ChoiceItem<WinterWallpaperLayerMode>> WinterWallpaperLayerChoices { get; } =
    [
        new(UiText.Get("Авто (рекомендуется)"), WinterWallpaperLayerMode.Auto),
        new(UiText.Get("Под всеми окнами (поверх Wallpaper Engine)"), WinterWallpaperLayerMode.BehindAllWindows),
        new(UiText.Get("За иконками рабочего стола (Progman)"), WinterWallpaperLayerMode.BehindDesktopIcons)
    ];

    public IReadOnlyList<ChoiceItem<WinterCursorTool>> WinterCursorToolChoices { get; } =
    [
        new(UiText.Get("🧤 Варежка (смахивать снег)"), WinterCursorTool.Mitten),
        new(UiText.Get("⛄ Снежки (катать и лепить)"), WinterCursorTool.Snowball),
        new(UiText.Get("🧹 Лопата (широкая уборка)"), WinterCursorTool.Shovel)
    ];

    public DeviceControlViewModel? DeviceControl { get; set; }
    public AudioCenterViewModel? AudioCenter { get; set; }
    public NotesManagerViewModel? NotesManager { get; set; }
    public PcRgbViewModel? PcRgb { get; set; }
    public WindowsCustomizationViewModel? WindowsCustomization { get; set; }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand ShowDevicesViewCommand { get; }
    public RelayCommand ShowAudioViewCommand { get; }
    public RelayCommand ShowNotesViewCommand { get; }
    public RelayCommand ShowControlViewCommand { get; }
    public RelayCommand ShowWinterViewCommand { get; }
    public RelayCommand ShowPcRgbViewCommand { get; }
    public RelayCommand ShowCustomizationViewCommand { get; }
    public RelayCommand ShowSettingsViewCommand { get; }
    public RelayCommand ToggleQuickThemeCommand { get; }
    public RelayCommand SelectThemeCommand { get; }
    public RelayCommand ToggleWinterQuickCommand { get; }
    public RelayCommand ToggleCatCursorQuickCommand { get; }
    public RelayCommand QuickCreateNoteCommand { get; }
    public RelayCommand QuickOpenQrCommand { get; }
    public RelayCommand ConfigureDeviceCommand { get; }
    public RelayCommand ResetTaskbarOffsetCommand { get; }
    public RelayCommand CheckForUpdatesCommand { get; }
    public RelayCommand InstallUpdateCommand { get; }
    public RelayCommand DismissUpdateBannerCommand { get; }
    public RelayCommand DismissWhatsNewCommand { get; }
    public RelayCommand ResetDefaultHotkeysCommand { get; }
    public RelayCommand TriggerSnowplowCommand { get; }
    public RelayCommand SpawnSnowmanCommand { get; }
    public RelayCommand ClearSnowCommand { get; }
    public RelayCommand PickCustomPlowImageCommand { get; }

    public event EventHandler? TaskbarLayoutChanged;
    public event EventHandler? UpdateInstallLaunched;
    public event EventHandler? HotkeysChanged;
    public event EventHandler<bool>? RightClickQrSettingChanged;
    public event EventHandler? WinterSettingsChanged;
    public event EventHandler? CatCursorSettingsChanged;
    public event EventHandler? ActiveViewChanged;
    public event EventHandler? TriggerSnowplowRequested;
    public event EventHandler? SpawnSnowmanRequested;
    public event EventHandler? ClearSnowRequested;
    public event EventHandler? QuickCreateNoteRequested;
    public event EventHandler? QuickOpenQrRequested;

    public bool IsDevicesView
    {
        get => !_isSettingsView && !_isControlView && !_isAudioView && !_isNotesView && !_isWinterView && !_isPcRgbView && !_isCustomizationView;
        set
        {
            if (value)
            {
                _isSettingsView = false;
                _isControlView = false;
                _isAudioView = false;
                _isNotesView = false;
                _isWinterView = false;
                _isPcRgbView = false;
                _isCustomizationView = false;
                RaiseNavigationChanged();
            }
        }
    }

    public bool IsAudioView
    {
        get => _isAudioView;
        set
        {
            if (SetProperty(ref _isAudioView, value))
            {
                if (value)
                {
                    _isSettingsView = false;
                    _isControlView = false;
                    _isNotesView = false;
                    _isWinterView = false;
                    _isPcRgbView = false;
                    _isCustomizationView = false;
                }
                RaiseNavigationChanged();
            }
        }
    }

    public bool IsNotesView
    {
        get => _isNotesView;
        set
        {
            if (SetProperty(ref _isNotesView, value))
            {
                if (value)
                {
                    _isSettingsView = false;
                    _isControlView = false;
                    _isAudioView = false;
                    _isWinterView = false;
                    _isPcRgbView = false;
                    _isCustomizationView = false;
                }
                RaiseNavigationChanged();
            }
        }
    }

    public bool IsControlView
    {
        get => _isControlView;
        set
        {
            if (SetProperty(ref _isControlView, value))
            {
                if (value)
                {
                    _isSettingsView = false;
                    _isAudioView = false;
                    _isNotesView = false;
                    _isWinterView = false;
                    _isPcRgbView = false;
                    _isCustomizationView = false;
                }
                RaiseNavigationChanged();
            }
        }
    }

    public bool IsWinterView
    {
        get => _isWinterView;
        set
        {
            if (SetProperty(ref _isWinterView, value))
            {
                if (value)
                {
                    _isSettingsView = false;
                    _isControlView = false;
                    _isAudioView = false;
                    _isNotesView = false;
                    _isPcRgbView = false;
                    _isCustomizationView = false;
                }
                RaiseNavigationChanged();
            }
        }
    }

    public bool IsPcRgbView
    {
        get => _isPcRgbView;
        set
        {
            if (SetProperty(ref _isPcRgbView, value))
            {
                if (value)
                {
                    _isSettingsView = false;
                    _isControlView = false;
                    _isAudioView = false;
                    _isNotesView = false;
                    _isWinterView = false;
                    _isCustomizationView = false;
                }
                RaiseNavigationChanged();
            }
        }
    }

    public bool IsCustomizationView
    {
        get => _isCustomizationView;
        set
        {
            if (SetProperty(ref _isCustomizationView, value))
            {
                if (value)
                {
                    _isSettingsView = false;
                    _isControlView = false;
                    _isAudioView = false;
                    _isNotesView = false;
                    _isWinterView = false;
                    _isPcRgbView = false;
                    WindowsCustomization?.RefreshStatusAsync();
                }
                RaiseNavigationChanged();
            }
        }
    }

    public bool IsSettingsView
    {
        get => _isSettingsView;
        set
        {
            if (SetProperty(ref _isSettingsView, value))
            {
                if (value)
                {
                    _isControlView = false;
                    _isAudioView = false;
                    _isNotesView = false;
                    _isWinterView = false;
                    _isPcRgbView = false;
                    _isCustomizationView = false;
                }
                RaiseNavigationChanged();
            }
        }
    }

    public string CurrentSectionBreadcrumb =>
        _isAudioView ? UiText.Get("Аудиоцентр") :
        _isNotesView ? UiText.Get("Заметки и QR-код") :
        _isControlView ? UiText.Get("Управление и профили") :
        _isWinterView ? UiText.Get("Зима на рабочем столе") :
        _isPcRgbView ? UiText.Get("RGB Подсветка ПК") :
        _isCustomizationView ? UiText.Get("Кастомизация Windows 11") :
        _isSettingsView ? UiText.Get("Настройки") :
        UiText.Get("Устройства");

    private void RaiseNavigationChanged()
    {
        OnPropertyChanged(nameof(IsDevicesView));
        OnPropertyChanged(nameof(IsAudioView));
        OnPropertyChanged(nameof(IsNotesView));
        OnPropertyChanged(nameof(IsControlView));
        OnPropertyChanged(nameof(IsWinterView));
        OnPropertyChanged(nameof(IsPcRgbView));
        OnPropertyChanged(nameof(IsCustomizationView));
        OnPropertyChanged(nameof(IsSettingsView));
        OnPropertyChanged(nameof(CurrentSectionBreadcrumb));
        UpdateAudioFastMeterState();
        ActiveViewChanged?.Invoke(this, EventArgs.Empty);
    }

    // === Categorized Settings Quick-Filter Tabs ===
    public string SettingsCategory
    {
        get => _settingsCategory;
        set
        {
            if (SetProperty(ref _settingsCategory, value))
            {
                OnPropertyChanged(nameof(IsSettingsCatAll));
                OnPropertyChanged(nameof(IsSettingsCatGeneral));
                OnPropertyChanged(nameof(IsSettingsCatTaskbar));
                OnPropertyChanged(nameof(IsSettingsCatTools));
                OnPropertyChanged(nameof(IsSettingsCatNotifications));
                OnPropertyChanged(nameof(IsSettingsCatDevices));
                OnPropertyChanged(nameof(IsSettingsCatAbout));
                OnPropertyChanged(nameof(ShowSettingsGeneral));
                OnPropertyChanged(nameof(ShowSettingsTaskbar));
                OnPropertyChanged(nameof(ShowSettingsTools));
                OnPropertyChanged(nameof(ShowSettingsNotifications));
                OnPropertyChanged(nameof(ShowSettingsDevices));
                OnPropertyChanged(nameof(ShowSettingsAbout));
            }
        }
    }

    public bool IsSettingsCatAll { get => _settingsCategory == "All"; set { if (value) SettingsCategory = "All"; } }
    public bool IsSettingsCatGeneral { get => _settingsCategory == "General"; set { if (value) SettingsCategory = "General"; } }
    public bool IsSettingsCatTaskbar { get => _settingsCategory == "Taskbar"; set { if (value) SettingsCategory = "Taskbar"; } }
    public bool IsSettingsCatTools { get => _settingsCategory == "Tools"; set { if (value) SettingsCategory = "Tools"; } }
    public bool IsSettingsCatNotifications { get => _settingsCategory == "Notifications"; set { if (value) SettingsCategory = "Notifications"; } }
    public bool IsSettingsCatDevices { get => _settingsCategory == "Devices"; set { if (value) SettingsCategory = "Devices"; } }
    public bool IsSettingsCatAbout { get => _settingsCategory == "About"; set { if (value) SettingsCategory = "About"; } }

    public bool ShowSettingsGeneral => _settingsCategory is "All" or "General";
    public bool ShowSettingsTaskbar => _settingsCategory is "All" or "Taskbar";
    public bool ShowSettingsTools => _settingsCategory is "All" or "Tools";
    public bool ShowSettingsNotifications => _settingsCategory is "All" or "Notifications";
    public bool ShowSettingsDevices => _settingsCategory is "All" or "Devices";
    public bool ShowSettingsAbout => _settingsCategory is "All" or "About";

    // === Home Dashboard KPI Helpers ===
    public bool HasConnectedBadge => _connectedCount > 0;
    public int LowBatteryCount => _lowBatteryCount;
    public int ChargingCount => _chargingCount;
    public bool HasLowBatteryDevices => _lowBatteryCount > 0;
    public bool HasChargingDevices => _chargingCount > 0;
    public string BatteryHealthSummaryText =>
        _connectedCount == 0 ? UiText.Get("Нет активных") :
        _lowBatteryCount > 0 ? UiText.Format("Низкий заряд: {0}", _lowBatteryCount) :
        UiText.Get("Заряд в норме");
    public string ChargingSummaryText => UiText.Format("Заряжается: {0}", _chargingCount);

    // === Sidebar Quick Theme Toggle ===
    public string QuickThemeGlyph => _themeService.IsDarkTheme ? "\uE706" : "\uE708";
    public string QuickThemeLabel => _themeService.IsDarkTheme ? UiText.Get("Светлая тема") : UiText.Get("Тёмная тема");

    public bool IsFlyoutDevicesTab
    {
        get => !_isFlyoutAudioTab;
        set
        {
            if (value && _isFlyoutAudioTab)
            {
                _isFlyoutAudioTab = false;
                OnPropertyChanged(nameof(IsFlyoutDevicesTab));
                OnPropertyChanged(nameof(IsFlyoutAudioTab));
                UpdateAudioFastMeterState();
            }
        }
    }

    public bool IsFlyoutAudioTab
    {
        get => _isFlyoutAudioTab;
        set
        {
            if (SetProperty(ref _isFlyoutAudioTab, value))
            {
                OnPropertyChanged(nameof(IsFlyoutDevicesTab));
                UpdateAudioFastMeterState();
            }
        }
    }

    public void SetMainWindowVisible(bool visible)
    {
        _isMainWindowVisible = visible;
        UpdateAudioFastMeterState();
    }

    public void SetFlyoutVisible(bool visible)
    {
        _isFlyoutVisible = visible;
        UpdateAudioFastMeterState();
    }

    private void UpdateAudioFastMeterState()
    {
        bool needFast = (_isMainWindowVisible && _isAudioView) || (_isFlyoutVisible && _isFlyoutAudioTab);
        AudioCenter?.SetFastMeterMode(needFast);
        DeviceControl?.SetLivePollingActive(_isMainWindowVisible && _isControlView);
        PcRgb?.SetTabActive(_isMainWindowVisible && _isPcRgbView);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    public bool IsBluetoothEnabled
    {
        get => _isBluetoothEnabled;
        private set
        {
            if (SetProperty(ref _isBluetoothEnabled, value))
                OnPropertyChanged(nameof(ShowBluetoothWarning));
        }
    }

    public bool ShowBluetoothWarning => !_isBluetoothEnabled;

    public bool IsTaskbarDark
    {
        get => _isTaskbarDark;
        private set => SetProperty(ref _isTaskbarDark, value);
    }

    public int ConnectedCount
    {
        get => _connectedCount;
        private set
        {
            if (SetProperty(ref _connectedCount, value))
                OnPropertyChanged(nameof(HeaderSubtitle));
        }
    }

    public int TotalKnownCount
    {
        get => _totalKnownCount;
        private set
        {
            if (SetProperty(ref _totalKnownCount, value))
                OnPropertyChanged(nameof(HeaderSubtitle));
        }
    }

    public bool HasMainDevices => MainDevices.Count > 0;
    public bool HasNoMainDevices => MainDevices.Count == 0;
    public bool HasFlyoutDevices => FlyoutDevices.Count > 0;
    public bool HasNoFlyoutDevices => FlyoutDevices.Count == 0;
    public bool HasTaskbarDevices => TaskbarDevices.Count > 0;
    public bool HasAnyTaskbarContent => HasTaskbarDevices || ShowNetworkSpeedInTaskbar || ShowAudioWidgetInTaskbar;
    public bool ShowTaskbarSpeedSeparator => HasTaskbarDevices && ShowNetworkSpeedInTaskbar;
    public bool ShowTaskbarAudioSeparator => ShowAudioWidgetInTaskbar && (HasTaskbarDevices || ShowNetworkSpeedInTaskbar);

    public string DownloadSpeedText
    {
        get => _downloadSpeedText;
        private set => SetProperty(ref _downloadSpeedText, value);
    }

    public string UploadSpeedText
    {
        get => _uploadSpeedText;
        private set => SetProperty(ref _uploadSpeedText, value);
    }

    // === Updater Bindings ===
    public string CurrentAppVersion => UpdateService.CurrentVersionDisplay;

    public bool HasAvailableUpdate => _availableUpdate is not null;
    public bool IsUpdateBannerVisible => _availableUpdate is not null && !_isUpdateBannerDismissed;

    public string AvailableUpdateTitle => _availableUpdate is not null
        ? UiText.Format("Доступно обновление v{0}", _availableUpdate.Version.ToString(3))
        : string.Empty;

    public string AvailableUpdateSummary
    {
        get
        {
            if (_availableUpdate is null) return string.Empty;
            if (string.IsNullOrWhiteSpace(_availableUpdate.ReleaseNotes))
                return UiText.Get("Нажмите «Обновить сейчас» для автоматической загрузки и установки.");

            var lines = _availableUpdate.ReleaseNotes
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => l.StartsWith('-') || l.StartsWith('*') || l.StartsWith('•'))
                .Select(l => "• " + l.TrimStart('-', '*', '•', ' ').Replace("**", ""))
                .Take(4)
                .ToList();

            if (lines.Count > 0)
                return UiText.Get("Что нового:\n") + string.Join("\n", lines);

            var firstLine = _availableUpdate.ReleaseNotes
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.TrimStart('#', '-', '*', ' ') ?? string.Empty;

            return firstLine.Length > 180 ? firstLine[..179] + "…" : firstLine;
        }
    }

    // === Post-Update "Что нового" Banner ===
    public bool IsWhatsNewBannerVisible
    {
        get => _isWhatsNewBannerVisible;
        private set => SetProperty(ref _isWhatsNewBannerVisible, value);
    }

    public string WhatsNewTitle => UiText.Format("Что нового в {0}", UpdateService.CurrentVersionDisplay);

    public string WhatsNewHighlights =>
        UiText.Get("• Английский язык теперь доступен в главном окне, в трее, на панели задач, в подсказках и уведомлениях.\n") +
        UiText.Get("• Выберите язык в «Настройки → Общие и тема». Выбор применяется при следующем запуске.\n") +
        UiText.Get("• Улучшено распознавание приёмников AJAZZ AK820 Pro и чтение заряда после пробуждения клавиатуры.");

    public void CheckAndShowPostUpdateWhatsNew()
    {
        string current = UpdateService.CurrentVersionDisplay;
        string lastSeen = _settingsService.Current.LastSeenAppVersion ?? string.Empty;
        if (!string.Equals(lastSeen, current, StringComparison.OrdinalIgnoreCase))
        {
            _settingsService.Update(s => s.LastSeenAppVersion = current);
            IsWhatsNewBannerVisible = true;
            _notificationService?.NotifyPostUpdateWhatsNew(
                current,
                UiText.Get("Английский интерфейс и обновлённый опрос заряда AJAZZ AK820 Pro."));
        }
    }

    // === Tools & Customizable Hotkey Bindings ===
    public bool EnableRightClickQrMenu
    {
        get => _settingsService.Current.EnableRightClickQrMenu;
        set
        {
            if (_settingsService.Current.EnableRightClickQrMenu == value) return;
            _settingsService.Update(s => s.EnableRightClickQrMenu = value);
            OnPropertyChanged();
            RightClickQrSettingChanged?.Invoke(this, value);
        }
    }

    public string QrCodeHotkeyText => _settingsService.Current.QrCodeHotkey.DisplayText;
    public string QuickNoteHotkeyText => _settingsService.Current.QuickNoteHotkey.DisplayText;
    public string ToggleAllNotesHotkeyText => _settingsService.Current.ToggleAllNotesHotkey.DisplayText;

    public string QrCodeHotkeyError
    {
        get => _qrHotkeyError;
        private set { if (SetProperty(ref _qrHotkeyError, value)) OnPropertyChanged(nameof(HasQrHotkeyError)); }
    }
    public bool HasQrHotkeyError => !string.IsNullOrEmpty(_qrHotkeyError);

    public string QuickNoteHotkeyError
    {
        get => _noteHotkeyError;
        private set { if (SetProperty(ref _noteHotkeyError, value)) OnPropertyChanged(nameof(HasNoteHotkeyError)); }
    }
    public bool HasNoteHotkeyError => !string.IsNullOrEmpty(_noteHotkeyError);

    public string ToggleAllNotesHotkeyError
    {
        get => _toggleNotesHotkeyError;
        private set { if (SetProperty(ref _toggleNotesHotkeyError, value)) OnPropertyChanged(nameof(HasToggleNotesHotkeyError)); }
    }
    public bool HasToggleNotesHotkeyError => !string.IsNullOrEmpty(_toggleNotesHotkeyError);

    public void UpdateHotkey(string actionKey, HotkeyBinding binding)
    {
        _settingsService.Update(s =>
        {
            switch (actionKey)
            {
                case "qr": s.QrCodeHotkey = binding.Clone(); break;
                case "note": s.QuickNoteHotkey = binding.Clone(); break;
                case "toggleNotes": s.ToggleAllNotesHotkey = binding.Clone(); break;
            }
        });

        RaiseHotkeyDisplayChanged();
        HotkeysChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearHotkey(string actionKey) => UpdateHotkey(actionKey, new HotkeyBinding { VirtualKey = 0 });

    public void ApplyHotkeyRegistrationStatus(HotkeyRegistrationStatus status)
    {
        QrCodeHotkeyError = status.QrOk ? string.Empty : UiText.Get("Сочетание занято системой или другой программой");
        QuickNoteHotkeyError = status.QuickNoteOk ? string.Empty : UiText.Get("Сочетание занято системой или другой программой");
        ToggleAllNotesHotkeyError = status.ToggleNotesOk ? string.Empty : UiText.Get("Сочетание занято системой или другой программой");
    }

    private void RaiseHotkeyDisplayChanged()
    {
        OnPropertyChanged(nameof(QrCodeHotkeyText));
        OnPropertyChanged(nameof(QuickNoteHotkeyText));
        OnPropertyChanged(nameof(ToggleAllNotesHotkeyText));
    }

    public bool IsCheckingForUpdates
    {
        get => _isCheckingForUpdates;
        private set => SetProperty(ref _isCheckingForUpdates, value);
    }

    public bool IsDownloadingUpdate
    {
        get => _isDownloadingUpdate;
        private set
        {
            if (SetProperty(ref _isDownloadingUpdate, value))
                OnPropertyChanged(nameof(CanStartUpdate));
        }
    }

    public bool CanStartUpdate => !_isDownloadingUpdate;

    public double UpdateDownloadProgress
    {
        get => _updateDownloadProgress;
        private set => SetProperty(ref _updateDownloadProgress, value);
    }

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set => SetProperty(ref _updateStatusText, value);
    }

    public string TaskbarOverflowText
    {
        get => _taskbarOverflowText;
        private set => SetProperty(ref _taskbarOverflowText, value);
    }

    public bool HasTaskbarOverflow
    {
        get => _hasTaskbarOverflow;
        private set => SetProperty(ref _hasTaskbarOverflow, value);
    }

    public string HeaderSubtitle => ConnectedCount switch
    {
        0 => UiText.Get("Нет активных беспроводных устройств"),
        1 => UiText.Get("Подключено 1 устройство"),
        >= 2 and <= 4 => UiText.Format("Подключено {0} устройства", ConnectedCount),
        _ => UiText.Format("Подключено {0} устройств", ConnectedCount)
    };

    // === Settings bindings (auto-saved immediately) ===

    public bool StartWithWindows
    {
        get => _settingsService.Current.StartWithWindows;
        set
        {
            if (_settingsService.Current.StartWithWindows == value) return;
            _settingsService.Update(s => s.StartWithWindows = value);
            _startupService.SetEnabled(value);
            OnPropertyChanged();
        }
    }

    public bool MinimizeToTrayOnClose
    {
        get => _settingsService.Current.MinimizeToTrayOnClose;
        set
        {
            if (_settingsService.Current.MinimizeToTrayOnClose == value) return;
            _settingsService.Update(s => s.MinimizeToTrayOnClose = value);
            OnPropertyChanged();
        }
    }

    public bool StartMinimized
    {
        get => _settingsService.Current.StartMinimized;
        set
        {
            if (_settingsService.Current.StartMinimized == value) return;
            _settingsService.Update(s => s.StartMinimized = value);
            OnPropertyChanged();
        }
    }

    public bool AutoDiscoverDevices
    {
        get => _settingsService.Current.AutoDiscoverDevices;
        set
        {
            if (_settingsService.Current.AutoDiscoverDevices == value) return;
            _settingsService.Update(s => s.AutoDiscoverDevices = value);
            OnPropertyChanged();
        }
    }

    public int PollingIntervalSeconds
    {
        get => _settingsService.Current.PollingIntervalSeconds;
        set
        {
            if (_settingsService.Current.PollingIntervalSeconds == value) return;
            _settingsService.Update(s => s.PollingIntervalSeconds = value);
            OnPropertyChanged();
        }
    }

    public bool ShowTaskbarWidget
    {
        get => _settingsService.Current.ShowTaskbarWidget;
        set
        {
            if (_settingsService.Current.ShowTaskbarWidget == value) return;
            _settingsService.Update(s => s.ShowTaskbarWidget = value);
            OnPropertyChanged();
            TaskbarLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public TaskbarDisplayMode TaskbarDisplayMode
    {
        get => _settingsService.Current.TaskbarDisplayMode;
        set
        {
            if (_settingsService.Current.TaskbarDisplayMode == value) return;
            _settingsService.Update(s => s.TaskbarDisplayMode = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowTaskbarNames));
            OnPropertyChanged(nameof(ShowTaskbarIcons));
            TaskbarLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool ShowTaskbarNames => TaskbarDisplayMode == TaskbarDisplayMode.IconNamePercent;
    public bool ShowTaskbarIcons => TaskbarDisplayMode != TaskbarDisplayMode.Compact;

    public int TaskbarMaxDevices
    {
        get => _settingsService.Current.TaskbarMaxDevices;
        set
        {
            int clamped = Math.Clamp(value, 1, 8);
            if (_settingsService.Current.TaskbarMaxDevices == clamped) return;
            _settingsService.Update(s => s.TaskbarMaxDevices = clamped);
            OnPropertyChanged();
            RebuildCollections();
            TaskbarLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public int TaskbarHorizontalOffset
    {
        get => _settingsService.Current.TaskbarHorizontalOffset;
        set
        {
            int clamped = Math.Clamp(value, -1200, 1200);
            if (_settingsService.Current.TaskbarHorizontalOffset == clamped) return;
            _settingsService.Update(s => s.TaskbarHorizontalOffset = clamped);
            OnPropertyChanged();
            TaskbarLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool TaskbarAutoHideOnFullscreen
    {
        get => _settingsService.Current.TaskbarAutoHideOnFullscreen;
        set
        {
            if (_settingsService.Current.TaskbarAutoHideOnFullscreen == value) return;
            _settingsService.Update(s => s.TaskbarAutoHideOnFullscreen = value);
            OnPropertyChanged();
            TaskbarLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool ShowNetworkSpeedInTaskbar
    {
        get => _settingsService.Current.ShowNetworkSpeedInTaskbar;
        set
        {
            if (_settingsService.Current.ShowNetworkSpeedInTaskbar == value) return;
            _settingsService.Update(s => s.ShowNetworkSpeedInTaskbar = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasAnyTaskbarContent));
            OnPropertyChanged(nameof(ShowTaskbarSpeedSeparator));
            OnPropertyChanged(nameof(ShowTaskbarAudioSeparator));
            TaskbarLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool ShowAudioWidgetInTaskbar
    {
        get => _settingsService.Current.ShowAudioWidgetInTaskbar;
        set
        {
            if (_settingsService.Current.ShowAudioWidgetInTaskbar == value) return;
            _settingsService.Update(s => s.ShowAudioWidgetInTaskbar = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasAnyTaskbarContent));
            OnPropertyChanged(nameof(ShowTaskbarAudioSeparator));
            TaskbarLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public NetworkSpeedUnit NetworkSpeedUnit
    {
        get => _settingsService.Current.NetworkSpeedUnit;
        set
        {
            if (_settingsService.Current.NetworkSpeedUnit == value) return;
            _settingsService.Update(s => s.NetworkSpeedUnit = value);
            OnPropertyChanged();
        }
    }

    public bool AutoCheckUpdates
    {
        get => _settingsService.Current.AutoCheckUpdates;
        set
        {
            if (_settingsService.Current.AutoCheckUpdates == value) return;
            _settingsService.Update(s => s.AutoCheckUpdates = value);
            OnPropertyChanged();
        }
    }

    public AppTheme Theme
    {
        get => _settingsService.Current.Theme;
        set
        {
            if (_settingsService.Current.Theme == value) return;
            _settingsService.Update(s => s.Theme = value);
            SyncSelectedThemeCard();
            OnPropertyChanged();
            OnPropertyChanged(nameof(QuickThemeGlyph));
            OnPropertyChanged(nameof(QuickThemeLabel));
        }
    }

    public IReadOnlyList<ChoiceItem<AppLanguage>> LanguageChoices { get; } =
    [
        new("Русский", AppLanguage.Russian),
        new("English", AppLanguage.English)
    ];

    public AppLanguage Language
    {
        get => _settingsService.Current.Language;
        set
        {
            if (_settingsService.Current.Language == value) return;
            _settingsService.Update(s => s.Language = value);
            OnPropertyChanged();
        }
    }

    public bool MacOsAnimationsEnabled
    {
        get => _settingsService.Current.MacOsAnimationsEnabled;
        set
        {
            if (_settingsService.Current.MacOsAnimationsEnabled == value) return;
            _settingsService.Update(s => s.MacOsAnimationsEnabled = value);
            Themes.MacOsMotion.AnimationsEnabled = value;
            OnPropertyChanged();
        }
    }

    public bool TactileSoundFeedback
    {
        get => _settingsService.Current.TactileSoundFeedback;
        set
        {
            if (_settingsService.Current.TactileSoundFeedback == value) return;
            _settingsService.Update(s => s.TactileSoundFeedback = value);
            TactileFeedbackPlayer.Enabled = value;
            OnPropertyChanged();
        }
    }

    // === Interactive Animated Cat Cursor ("Кот-курсор") Settings ===
    public bool CatCursorEnabled
    {
        get => _settingsService.Current.CatCursor.Enabled;
        set
        {
            if (_settingsService.Current.CatCursor.Enabled == value) return;
            _settingsService.Update(s =>
            {
                s.CatCursor.Enabled = value;
                if (value && s.CatCursor.Mode == CatCursorMode.ReplaceArrowWithDot && s.Winter.RedWinterCursor)
                    s.Winter.RedWinterCursor = false;
            });
            OnPropertyChanged();
            OnPropertyChanged(nameof(WinterRedCursor));
            CatCursorSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public CatCursorVariant CatCursorVariant
    {
        get => _settingsService.Current.CatCursor.Variant;
        set
        {
            if (_settingsService.Current.CatCursor.Variant == value) return;
            _settingsService.Update(s => s.CatCursor.Variant = value);
            OnPropertyChanged();
            CatCursorSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public CatCursorMode CatCursorMode
    {
        get => _settingsService.Current.CatCursor.Mode;
        set
        {
            if (_settingsService.Current.CatCursor.Mode == value) return;
            _settingsService.Update(s =>
            {
                s.CatCursor.Mode = value;
                if (s.CatCursor.Enabled && value == CatCursorMode.ReplaceArrowWithDot && s.Winter.RedWinterCursor)
                    s.Winter.RedWinterCursor = false;
            });
            OnPropertyChanged();
            OnPropertyChanged(nameof(WinterRedCursor));
            CatCursorSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public double CatCursorScale
    {
        get => _settingsService.Current.CatCursor.Scale;
        set
        {
            double clamped = Math.Round(Math.Clamp(value, 0.65, 1.5), 2);
            if (Math.Abs(_settingsService.Current.CatCursor.Scale - clamped) < 0.005) return;
            _settingsService.Update(s => s.CatCursor.Scale = clamped);
            OnPropertyChanged();
            OnPropertyChanged(nameof(CatCursorScaleDisplay));
            CatCursorSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string CatCursorScaleDisplay => $"{(int)Math.Round(CatCursorScale * 100)}%";

    public bool CatCursorMeowOnVolume
    {
        get => _settingsService.Current.CatCursor.MeowOnVolumeChange;
        set
        {
            if (_settingsService.Current.CatCursor.MeowOnVolumeChange == value) return;
            _settingsService.Update(s => s.CatCursor.MeowOnVolumeChange = value);
            OnPropertyChanged();
            CatCursorSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool CatCursorReactToShakes
    {
        get => _settingsService.Current.CatCursor.ReactToShakes;
        set
        {
            if (_settingsService.Current.CatCursor.ReactToShakes == value) return;
            _settingsService.Update(s => s.CatCursor.ReactToShakes = value);
            OnPropertyChanged();
            CatCursorSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool CatCursorSleepWhenIdle
    {
        get => _settingsService.Current.CatCursor.SleepWhenIdle;
        set
        {
            if (_settingsService.Current.CatCursor.SleepWhenIdle == value) return;
            _settingsService.Update(s => s.CatCursor.SleepWhenIdle = value);
            OnPropertyChanged();
            CatCursorSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool CatCursorAutoPauseGames
    {
        get => _settingsService.Current.CatCursor.AutoPauseInFullscreenGames;
        set
        {
            if (_settingsService.Current.CatCursor.AutoPauseInFullscreenGames == value) return;
            _settingsService.Update(s => s.CatCursor.AutoPauseInFullscreenGames = value);
            OnPropertyChanged();
            CatCursorSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SyncSelectedThemeCard()
    {
        var current = _settingsService.Current.Theme;
        foreach (var card in ThemeGallery)
            card.IsSelected = card.Theme == current;
    }

    public bool HideDisconnectedDevices
    {
        get => _settingsService.Current.HideDisconnectedDevices;
        set
        {
            if (_settingsService.Current.HideDisconnectedDevices == value) return;
            _settingsService.Update(s => s.HideDisconnectedDevices = value);
            OnPropertyChanged();
            RebuildCollections();
        }
    }

    public bool NotificationsEnabled
    {
        get => _settingsService.Current.NotificationsEnabled;
        set
        {
            if (_settingsService.Current.NotificationsEnabled == value) return;
            _settingsService.Update(s => s.NotificationsEnabled = value);
            OnPropertyChanged();
        }
    }

    public int LowBatteryThreshold
    {
        get => _settingsService.Current.LowBatteryThreshold;
        set
        {
            if (_settingsService.Current.LowBatteryThreshold == value) return;
            _settingsService.Update(s => s.LowBatteryThreshold = value);
            OnPropertyChanged();
        }
    }

    public bool NotifyOnCriticalBattery
    {
        get => _settingsService.Current.NotifyOnCriticalBattery;
        set
        {
            if (_settingsService.Current.NotifyOnCriticalBattery == value) return;
            _settingsService.Update(s => s.NotifyOnCriticalBattery = value);
            OnPropertyChanged();
        }
    }

    public bool NotifyOnDeviceConnected
    {
        get => _settingsService.Current.NotifyOnDeviceConnected;
        set
        {
            if (_settingsService.Current.NotifyOnDeviceConnected == value) return;
            _settingsService.Update(s => s.NotifyOnDeviceConnected = value);
            OnPropertyChanged();
        }
    }

    public bool NotifyOnDeviceDisconnected
    {
        get => _settingsService.Current.NotifyOnDeviceDisconnected;
        set
        {
            if (_settingsService.Current.NotifyOnDeviceDisconnected == value) return;
            _settingsService.Update(s => s.NotifyOnDeviceDisconnected = value);
            OnPropertyChanged();
        }
    }

    // === Optional Winter Desktop Mode ("Зима на рабочем столе") ===

    public bool WinterEnabled
    {
        get => _settingsService.Current.Winter.Enabled;
        set
        {
            if (_settingsService.Current.Winter.Enabled == value) return;
            _settingsService.Update(s => s.Winter.Enabled = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsWinterDisabled));
            OnPropertyChanged(nameof(WinterStatusBadgeText));
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsWinterDisabled => !_settingsService.Current.Winter.Enabled;
    public string WinterStatusBadgeText => _settingsService.Current.Winter.Enabled ? UiText.Get("Вкл") : UiText.Get("Выкл");

    public SnowIntensity WinterIntensity
    {
        get => _settingsService.Current.Winter.Intensity;
        set
        {
            if (_settingsService.Current.Winter.Intensity == value) return;
            _settingsService.Update(s => s.Winter.Intensity = value);
            OnPropertyChanged();
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool WinterAccumulateOnWindows
    {
        get => _settingsService.Current.Winter.AccumulateOnWindows;
        set
        {
            if (_settingsService.Current.Winter.AccumulateOnWindows == value) return;
            _settingsService.Update(s => s.Winter.AccumulateOnWindows = value);
            OnPropertyChanged();
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool WinterCursorSweep
    {
        get => _settingsService.Current.Winter.CursorSweepEnabled;
        set
        {
            if (_settingsService.Current.Winter.CursorSweepEnabled == value) return;
            _settingsService.Update(s => s.Winter.CursorSweepEnabled = value);
            OnPropertyChanged();
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public WinterCursorTool WinterCursorTool
    {
        get => _settingsService.Current.Winter.CursorTool;
        set
        {
            if (_settingsService.Current.Winter.CursorTool == value) return;
            _settingsService.Update(s => s.Winter.CursorTool = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsWinterToolMitten));
            OnPropertyChanged(nameof(IsWinterToolSnowball));
            OnPropertyChanged(nameof(IsWinterToolShovel));
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsWinterToolMitten
    {
        get => _settingsService.Current.Winter.CursorTool == WinterCursorTool.Mitten;
        set { if (value) WinterCursorTool = WinterCursorTool.Mitten; }
    }

    public bool IsWinterToolSnowball
    {
        get => _settingsService.Current.Winter.CursorTool == WinterCursorTool.Snowball;
        set { if (value) WinterCursorTool = WinterCursorTool.Snowball; }
    }

    public bool IsWinterToolShovel
    {
        get => _settingsService.Current.Winter.CursorTool == WinterCursorTool.Shovel;
        set { if (value) WinterCursorTool = WinterCursorTool.Shovel; }
    }

    public bool WinterShowToolbar
    {
        get => _settingsService.Current.Winter.ShowWinterToolbar;
        set
        {
            if (_settingsService.Current.Winter.ShowWinterToolbar == value) return;
            _settingsService.Update(s => s.Winter.ShowWinterToolbar = value);
            OnPropertyChanged();
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool WinterRedCursor
    {
        get => _settingsService.Current.Winter.RedWinterCursor;
        set
        {
            if (_settingsService.Current.Winter.RedWinterCursor == value) return;
            _settingsService.Update(s =>
            {
                s.Winter.RedWinterCursor = value;
                if (value && s.CatCursor.Enabled && s.CatCursor.Mode == CatCursorMode.ReplaceArrowWithDot)
                    s.CatCursor.Mode = CatCursorMode.CompanionNearCursor;
            });
            OnPropertyChanged();
            OnPropertyChanged(nameof(CatCursorMode));
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RefreshWinterStateFromSettings()
    {
        OnPropertyChanged(nameof(WinterEnabled));
        OnPropertyChanged(nameof(IsWinterDisabled));
        OnPropertyChanged(nameof(WinterStatusBadgeText));
        OnPropertyChanged(nameof(WinterCursorTool));
        OnPropertyChanged(nameof(IsWinterToolMitten));
        OnPropertyChanged(nameof(IsWinterToolSnowball));
        OnPropertyChanged(nameof(IsWinterToolShovel));
        OnPropertyChanged(nameof(WinterShowToolbar));
        OnPropertyChanged(nameof(WinterRedCursor));
    }

    public bool WinterEnableGarlands
    {
        get => _settingsService.Current.Winter.EnableGarlands;
        set
        {
            if (_settingsService.Current.Winter.EnableGarlands == value) return;
            _settingsService.Update(s => s.Winter.EnableGarlands = value);
            OnPropertyChanged();
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public GarlandMode WinterGarlandMode
    {
        get => _settingsService.Current.Winter.GarlandStyle;
        set
        {
            if (_settingsService.Current.Winter.GarlandStyle == value) return;
            _settingsService.Update(s => s.Winter.GarlandStyle = value);
            OnPropertyChanged();
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool WinterEnableSnowplow
    {
        get => _settingsService.Current.Winter.EnableSnowplow;
        set
        {
            if (_settingsService.Current.Winter.EnableSnowplow == value) return;
            _settingsService.Update(s => s.Winter.EnableSnowplow = value);
            OnPropertyChanged();
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public SnowplowVehicle WinterPlowVehicle
    {
        get => _settingsService.Current.Winter.PlowVehicle;
        set
        {
            if (_settingsService.Current.Winter.PlowVehicle == value) return;
            _settingsService.Update(s => s.Winter.PlowVehicle = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustomPlowVehicleSelected));
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsCustomPlowVehicleSelected => _settingsService.Current.Winter.PlowVehicle == SnowplowVehicle.CustomImage;

    public string WinterCustomPlowImageName =>
        string.IsNullOrWhiteSpace(_settingsService.Current.Winter.CustomPlowImagePath)
            ? UiText.Get("Файл не выбран (по умолчанию трактор)")
            : System.IO.Path.GetFileName(_settingsService.Current.Winter.CustomPlowImagePath);

    public bool WinterRemoveCustomBackground
    {
        get => _settingsService.Current.Winter.RemoveCustomImageBackground;
        set
        {
            if (_settingsService.Current.Winter.RemoveCustomImageBackground == value) return;
            _settingsService.Update(s => s.Winter.RemoveCustomImageBackground = value);
            OnPropertyChanged();
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public WinterWallpaperScene WinterWallpaperScene
    {
        get => _settingsService.Current.Winter.WallpaperScene;
        set
        {
            if (_settingsService.Current.Winter.WallpaperScene == value) return;
            _settingsService.Update(s => s.Winter.WallpaperScene = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsWinterWallpaperActive));
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsWinterWallpaperActive => _settingsService.Current.Winter.WallpaperScene != WinterWallpaperScene.None;

    public WinterWallpaperLayerMode WinterWallpaperLayerMode
    {
        get => _settingsService.Current.Winter.WallpaperLayerMode;
        set
        {
            if (_settingsService.Current.Winter.WallpaperLayerMode == value) return;
            _settingsService.Update(s => s.Winter.WallpaperLayerMode = value);
            OnPropertyChanged();
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool WinterPauseInFullscreen
    {
        get => _settingsService.Current.Winter.PauseInFullscreen;
        set
        {
            if (_settingsService.Current.Winter.PauseInFullscreen == value) return;
            _settingsService.Update(s => s.Winter.PauseInFullscreen = value);
            OnPropertyChanged();
            WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public MainViewModel(
        SettingsService settingsService,
        DeviceMonitorService monitorService,
        StartupService startupService,
        ThemeService themeService,
        Dispatcher dispatcher,
        NetworkSpeedService? networkSpeedService = null,
        UpdateService? updateService = null,
        NotificationService? notificationService = null)
    {
        _settingsService = settingsService;
        _monitorService = monitorService;
        _startupService = startupService;
        _themeService = themeService;
        _networkSpeedService = networkSpeedService;
        _updateService = updateService;
        _notificationService = notificationService;
        _dispatcher = dispatcher;

        _isBluetoothEnabled = monitorService.IsBluetoothEnabled;
        _isTaskbarDark = themeService.IsTaskbarDark;
        _updateStatusText = UiText.Format("Текущая версия: {0}", UpdateService.CurrentVersionDisplay);

        RefreshCommand = new RelayCommand(async () => await ExecuteRefreshAsync());
        ShowDevicesViewCommand = new RelayCommand(() => IsDevicesView = true);
        ShowAudioViewCommand = new RelayCommand(() => IsAudioView = true);
        ShowNotesViewCommand = new RelayCommand(() => IsNotesView = true);
        ShowControlViewCommand = new RelayCommand(() => IsControlView = true);
        ShowWinterViewCommand = new RelayCommand(() => IsWinterView = true);
        ShowPcRgbViewCommand = new RelayCommand(() => IsPcRgbView = true);
        ShowCustomizationViewCommand = new RelayCommand(() => IsCustomizationView = true);
        ShowSettingsViewCommand = new RelayCommand(() => IsSettingsView = true);
        ToggleQuickThemeCommand = new RelayCommand(() =>
        {
            Theme = _themeService.IsDarkTheme ? AppTheme.Light : AppTheme.Dark;
        });
        SelectThemeCommand = new RelayCommand(param =>
        {
            if (param is AppTheme t)
                Theme = t;
        });
        ToggleWinterQuickCommand = new RelayCommand(() => WinterEnabled = !WinterEnabled);
        ToggleCatCursorQuickCommand = new RelayCommand(() => CatCursorEnabled = !CatCursorEnabled);
        QuickCreateNoteCommand = new RelayCommand(() => QuickCreateNoteRequested?.Invoke(this, EventArgs.Empty));
        QuickOpenQrCommand = new RelayCommand(() => QuickOpenQrRequested?.Invoke(this, EventArgs.Empty));
        ConfigureDeviceCommand = new RelayCommand(param =>
        {
            if (param is string devId && DeviceControl is not null)
            {
                DeviceControl.SelectDeviceById(devId);
            }
            IsControlView = true;
        });
        ResetTaskbarOffsetCommand = new RelayCommand(() => TaskbarHorizontalOffset = 0);
        CheckForUpdatesCommand = new RelayCommand(async () => await CheckForUpdatesAsync(silent: false));
        InstallUpdateCommand = new RelayCommand(async () => await InstallAvailableUpdateAsync());
        DismissUpdateBannerCommand = new RelayCommand(() =>
        {
            _isUpdateBannerDismissed = true;
            OnPropertyChanged(nameof(IsUpdateBannerVisible));
        });
        DismissWhatsNewCommand = new RelayCommand(() => IsWhatsNewBannerVisible = false);
        ResetDefaultHotkeysCommand = new RelayCommand(() =>
        {
            _settingsService.Update(s =>
            {
                s.QrCodeHotkey = new HotkeyBinding { Ctrl = true, Alt = true, VirtualKey = 0x51 };
                s.QuickNoteHotkey = new HotkeyBinding { Ctrl = true, Alt = true, VirtualKey = 0x4E };
                s.ToggleAllNotesHotkey = new HotkeyBinding { Ctrl = true, Alt = true, VirtualKey = 0x48 };
            });
            RaiseHotkeyDisplayChanged();
            HotkeysChanged?.Invoke(this, EventArgs.Empty);
        });
        TriggerSnowplowCommand = new RelayCommand(() => TriggerSnowplowRequested?.Invoke(this, EventArgs.Empty));
        SpawnSnowmanCommand = new RelayCommand(() => SpawnSnowmanRequested?.Invoke(this, EventArgs.Empty));
        ClearSnowCommand = new RelayCommand(() => ClearSnowRequested?.Invoke(this, EventArgs.Empty));
        PickCustomPlowImageCommand = new RelayCommand(() =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = UiText.Get("Выберите фото или картинку для снегоуборщика (кот, друг, логотип)"),
                Filter = UiText.Get("Изображения (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|Все файлы (*.*)|*.*")
            };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FileName))
            {
                _settingsService.Update(s =>
                {
                    s.Winter.CustomPlowImagePath = dlg.FileName;
                    s.Winter.PlowVehicle = SnowplowVehicle.CustomImage;
                });
                OnPropertyChanged(nameof(WinterPlowVehicle));
                OnPropertyChanged(nameof(IsCustomPlowVehicleSelected));
                OnPropertyChanged(nameof(WinterCustomPlowImageName));
                WinterSettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        });

        _monitorService.DevicesUpdated += OnDevicesUpdated;
        _monitorService.BluetoothStateChanged += OnBluetoothStateChanged;
        _themeService.TaskbarThemeChanged += OnTaskbarThemeChanged;
        _themeService.ThemeChanged += OnAppThemeChanged;
        if (_networkSpeedService is not null)
        {
            _networkSpeedService.SpeedUpdated += OnNetworkSpeedUpdated;
        }

        _timestampTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(10)
        };
        _timestampTimer.Tick += (_, _) =>
        {
            foreach (var card in _cardCache.Values)
                card.RefreshRelativeTimestamp();
        };
        _timestampTimer.Start();

        // Populate persisted device preferences & active theme swatch card
        SyncSelectedThemeCard();
        RebuildDevicePreferenceList();
    }

    public async Task ExecuteRefreshAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            await _monitorService.RefreshNowAsync();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private void OnDevicesUpdated(object? sender, IReadOnlyList<WirelessDevice> devices)
    {
        _dispatcher.BeginInvoke(() =>
        {
            _latestRawDevices = devices;

            // Ensure every discovered device has a preference entry (auto-saved when new devices appear)
            bool addedNewPref = false;
            foreach (var dev in devices)
            {
                if (!_settingsService.Current.DevicePreferences.ContainsKey(dev.Id))
                {
                    _settingsService.Current.GetOrCreateDevicePreference(dev.Id, dev.Name, dev.DeviceType);
                    addedNewPref = true;
                }
                else
                {
                    var pref = _settingsService.Current.DevicePreferences[dev.Id];
                    pref.LastKnownName = dev.Name;
                    if (dev.DeviceType != DeviceType.Other)
                        pref.LastKnownType = dev.DeviceType;
                }
            }

            if (addedNewPref)
            {
                _settingsService.Save();
            }

            RebuildCollections();
            RebuildDevicePreferenceList();
            TaskbarLayoutChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void RebuildCollections()
    {
        var settings = _settingsService.Current;
        var mainList = new List<DeviceCardViewModel>();
        var flyoutList = new List<DeviceCardViewModel>();
        var taskbarAllConnected = new List<DeviceCardViewModel>();

        int connectedCount = 0;
        int lowBatteryCount = 0;
        int chargingCount = 0;
        int lowThreshold = Math.Clamp(settings.LowBatteryThreshold, 5, 50);

        foreach (var dev in _latestRawDevices)
        {
            if (dev.IsConnected)
            {
                connectedCount++;
                if (dev.IsCharging)
                    chargingCount++;
                else if (dev.BatteryPercent.HasValue && dev.BatteryPercent.Value <= lowThreshold)
                    lowBatteryCount++;
            }

            if (!_cardCache.TryGetValue(dev.Id, out var card))
            {
                card = new DeviceCardViewModel(dev);
                _cardCache[dev.Id] = card;
            }
            else
            {
                card.UpdateFrom(dev);
            }

            var pref = settings.GetOrCreateDevicePreference(dev.Id, dev.Name, dev.DeviceType);
            card.ShowInTaskbar = pref.ShowInTaskbar;

            if (pref.ShowInMainWindow)
            {
                if (dev.IsConnected || !settings.HideDisconnectedDevices)
                    mainList.Add(card);
            }

            if (dev.IsConnected && pref.ShowInMainWindow)
            {
                flyoutList.Add(card);
            }

            if (dev.IsConnected && pref.ShowInTaskbar)
            {
                taskbarAllConnected.Add(card);
            }
        }

        SyncObservableCollection(MainDevices, mainList);
        SyncObservableCollection(FlyoutDevices, flyoutList);

        int maxTb = Math.Clamp(settings.TaskbarMaxDevices, 1, 8);
        var tbVisible = taskbarAllConnected.Take(maxTb).ToList();
        SyncObservableCollection(TaskbarDevices, tbVisible);

        int overflow = Math.Max(0, taskbarAllConnected.Count - tbVisible.Count);
        HasTaskbarOverflow = overflow > 0;
        TaskbarOverflowText = overflow > 0 ? $"+{overflow}" : string.Empty;

        ConnectedCount = connectedCount;
        TotalKnownCount = _latestRawDevices.Count;
        _lowBatteryCount = lowBatteryCount;
        _chargingCount = chargingCount;

        OnPropertyChanged(nameof(HasConnectedBadge));
        OnPropertyChanged(nameof(LowBatteryCount));
        OnPropertyChanged(nameof(ChargingCount));
        OnPropertyChanged(nameof(HasLowBatteryDevices));
        OnPropertyChanged(nameof(HasChargingDevices));
        OnPropertyChanged(nameof(BatteryHealthSummaryText));
        OnPropertyChanged(nameof(ChargingSummaryText));
        OnPropertyChanged(nameof(HasMainDevices));
        OnPropertyChanged(nameof(HasNoMainDevices));
        OnPropertyChanged(nameof(HasFlyoutDevices));
        OnPropertyChanged(nameof(HasNoFlyoutDevices));
        OnPropertyChanged(nameof(HasTaskbarDevices));
        OnPropertyChanged(nameof(HasAnyTaskbarContent));
        OnPropertyChanged(nameof(ShowTaskbarSpeedSeparator));
        OnPropertyChanged(nameof(ShowTaskbarAudioSeparator));
    }

    private void RebuildDevicePreferenceList()
    {
        var liveById = _latestRawDevices.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        var existingById = DevicePreferences.ToDictionary(p => p.DeviceId, StringComparer.OrdinalIgnoreCase);

        var orderedIds = _settingsService.Current.DevicePreferences
            .OrderByDescending(kv => liveById.TryGetValue(kv.Key, out var d) && d.IsConnected)
            .ThenBy(kv => kv.Value.LastKnownName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var desired = new List<DevicePreferenceViewModel>();
        foreach (var (id, pref) in orderedIds)
        {
            liveById.TryGetValue(id, out var live);
            string displayName = live?.Name ?? (string.IsNullOrWhiteSpace(pref.LastKnownName) ? id : pref.LastKnownName);
            DeviceType displayType = live?.DeviceType ?? pref.LastKnownType;
            bool connected = live?.IsConnected ?? false;

            if (existingById.TryGetValue(id, out var vm))
            {
                vm.Name = displayName;
                vm.DeviceType = displayType;
                vm.IsConnected = connected;
                desired.Add(vm);
            }
            else
            {
                desired.Add(new DevicePreferenceViewModel(
                    id,
                    displayName,
                    displayType,
                    connected,
                    pref.ShowInMainWindow,
                    pref.ShowInTaskbar,
                    OnDevicePreferenceToggled));
            }
        }

        SyncObservableCollection(DevicePreferences, desired);
    }

    private void OnDevicePreferenceToggled(string deviceId, bool showInMain, bool showInTaskbar)
    {
        _settingsService.Update(s =>
        {
            var pref = s.GetOrCreateDevicePreference(deviceId);
            pref.ShowInMainWindow = showInMain;
            pref.ShowInTaskbar = showInTaskbar;
        });

        RebuildCollections();
        TaskbarLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void SyncObservableCollection<T>(ObservableCollection<T> target, IList<T> desired)
    {
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(target[i]))
                target.RemoveAt(i);
        }

        for (int i = 0; i < desired.Count; i++)
        {
            int curIdx = target.IndexOf(desired[i]);
            if (curIdx < 0)
            {
                target.Insert(i, desired[i]);
            }
            else if (curIdx != i)
            {
                target.Move(curIdx, i);
            }
        }
    }

    private void OnBluetoothStateChanged(object? sender, bool enabled)
    {
        _dispatcher.BeginInvoke(() => IsBluetoothEnabled = enabled);
    }

    private void OnTaskbarThemeChanged(object? sender, bool isDark)
    {
        _dispatcher.BeginInvoke(() => IsTaskbarDark = isDark);
    }

    private void OnNetworkSpeedUpdated(object? sender, NetworkSpeedSnapshot snap)
    {
        _dispatcher.BeginInvoke(() =>
        {
            DownloadSpeedText = snap.DownloadText;
            UploadSpeedText = snap.UploadText;
        });
    }

    public async Task CheckForUpdatesAsync(bool silent = false)
    {
        if (_updateService is null || IsCheckingForUpdates || IsDownloadingUpdate)
            return;

        IsCheckingForUpdates = true;
        if (!silent)
            UpdateStatusText = UiText.Get("Проверка обновлений на GitHub...");

        try
        {
            var (release, status, hasUpdate) = await _updateService.CheckForUpdatesAsync();
            await _dispatcher.InvokeAsync(() =>
            {
                UpdateStatusText = status;
                if (hasUpdate && release is not null)
                {
                    _availableUpdate = release;
                    _isUpdateBannerDismissed = false;
                    OnPropertyChanged(nameof(HasAvailableUpdate));
                    OnPropertyChanged(nameof(IsUpdateBannerVisible));
                    OnPropertyChanged(nameof(AvailableUpdateTitle));
                    OnPropertyChanged(nameof(AvailableUpdateSummary));
                    _notificationService?.NotifyUpdateAvailable(release);
                }
            });
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private async Task InstallAvailableUpdateAsync()
    {
        if (_updateService is null || _availableUpdate is null || IsDownloadingUpdate)
            return;

        IsDownloadingUpdate = true;
        UpdateDownloadProgress = 0;
        UpdateStatusText = UiText.Get("Загрузка обновления...");

        try
        {
            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                UpdateDownloadProgress = p.Percent;
                UpdateStatusText = p.TotalMb > 0
                    ? UiText.Format("Загрузка обновления: {0:F0}% ({1:F1} / {2:F1} МБ)", p.Percent, p.DownloadedMb, p.TotalMb)
                    : UiText.Format("Загрузка обновления: {0:F1} МБ", p.DownloadedMb);
            });

            var (launched, msg) = await _updateService.DownloadAndLaunchInstallerAsync(_availableUpdate, progress);
            UpdateStatusText = msg;

            if (launched)
            {
                UpdateInstallLaunched?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            IsDownloadingUpdate = false;
        }
    }

    public void Dispose()
    {
        _timestampTimer.Stop();
        _monitorService.DevicesUpdated -= OnDevicesUpdated;
        _monitorService.BluetoothStateChanged -= OnBluetoothStateChanged;
        _themeService.TaskbarThemeChanged -= OnTaskbarThemeChanged;
        _themeService.ThemeChanged -= OnAppThemeChanged;
        if (_networkSpeedService is not null)
            _networkSpeedService.SpeedUpdated -= OnNetworkSpeedUpdated;
    }

    private void OnAppThemeChanged(object? sender, bool isDark)
    {
        _dispatcher.BeginInvoke(() =>
        {
            OnPropertyChanged(nameof(QuickThemeGlyph));
            OnPropertyChanged(nameof(QuickThemeLabel));
        });
    }
}
