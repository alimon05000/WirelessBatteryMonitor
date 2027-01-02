using WirelessBatteryMonitor.Localization;
using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.DeviceControl;
using Color = System.Windows.Media.Color;

namespace WirelessBatteryMonitor.ViewModels;

public sealed class ConfigurableDeviceItemViewModel : ObservableObject
{
    public ConfigurableDevice Model { get; }
    public string Id => Model.Id;
    public string Name => Model.Name;
    public string IconGlyph => Model.DeviceType.ToFluentGlyph();
    public string Subtitle => $"{Model.DeviceType.ToRussianLabel()} • {Model.ConnectionType.ToRussianLabel()}";
    public bool IsConnected => Model.IsConnected;
    public string StatusText => Model.IsConnected ? UiText.Get("Подключено") : UiText.Get("Не в сети");
    public string CapabilityBadge
    {
        get
        {
            var tags = new List<string>();
            if (Model.Capabilities.SupportsHardwareDpi) tags.Add("DPI");
            if (Model.Capabilities.SupportsHardwarePollingRate) tags.Add(UiText.Get("Гц"));
            if (Model.Capabilities.SupportsGamepadCalibration) tags.Add(UiText.Get("Стики"));
            if (Model.Capabilities.SupportsHardwareRgb) tags.Add("RGB");
            if (Model.Capabilities.SupportsGamepadRumble && tags.Count < 3) tags.Add(UiText.Get("Вибро"));
            if (Model.Capabilities.SupportsKeyRemap) tags.Add(UiText.Get("Клавиши"));
            if (Model.Capabilities.SupportsMouseButtonRemap && tags.Count < 2) tags.Add(UiText.Get("Кнопки"));
            return string.Join(" · ", tags);
        }
    }

    public ConfigurableDeviceItemViewModel(ConfigurableDevice model) => Model = model;
}

public sealed class KeyRemapRuleViewModel : ObservableObject
{
    private readonly Action _onChanged;
    private bool _isEnabled;

    public KeyRemapRule Model { get; }

    public string SourceLabel => VirtualKeyCatalog.GetKeyName(Model.SourceVirtualKey);
    public string TargetLabel => VirtualKeyCatalog.GetActionDescription(Model.ActionKind, Model.TargetVirtualKey);

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                Model.IsEnabled = value;
                _onChanged();
            }
        }
    }

    public KeyRemapRuleViewModel(KeyRemapRule model, Action onChanged)
    {
        Model = model;
        _isEnabled = model.IsEnabled;
        _onChanged = onChanged;
    }
}

public sealed class MouseButtonRemapViewModel : ObservableObject
{
    private readonly Action _onChanged;
    private bool _isEnabled;
    private RemapActionKind _actionKind;
    private int _targetVirtualKey;

    public MouseRemapSource SourceButton { get; }
    public string ButtonLabel => VirtualKeyCatalog.GetMouseButtonLabel(SourceButton);

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
                _onChanged();
        }
    }

    public RemapActionKind ActionKind
    {
        get => _actionKind;
        set
        {
            if (SetProperty(ref _actionKind, value))
            {
                OnPropertyChanged(nameof(NeedsTargetKey));
                _onChanged();
            }
        }
    }

    public int TargetVirtualKey
    {
        get => _targetVirtualKey;
        set
        {
            if (SetProperty(ref _targetVirtualKey, value))
                _onChanged();
        }
    }

    public bool NeedsTargetKey => _actionKind == RemapActionKind.Key;

    public MouseButtonRemapViewModel(MouseRemapSource source, MouseButtonRemap? existing, Action onChanged)
    {
        SourceButton = source;
        _onChanged = onChanged;
        _isEnabled = existing?.IsEnabled ?? false;
        _actionKind = existing?.ActionKind ?? RemapActionKind.VolumeUp;
        _targetVirtualKey = existing is { TargetVirtualKey: > 0 } ? existing.TargetVirtualKey : 0x20;
    }

    public MouseButtonRemap ToModel() => new()
    {
        SourceButton = SourceButton,
        ActionKind = ActionKind,
        TargetVirtualKey = TargetVirtualKey,
        IsEnabled = IsEnabled
    };
}

public sealed class ColorSwatchOption(string name, string hex)
{
    public string Name { get; } = name;
    public string Hex { get; } = hex;
    public SolidColorBrush Brush { get; } = CreateBrush(hex);

    private static SolidColorBrush CreateBrush(string hex)
    {
        var (r, g, b) = LogitechHidppControlBackend.ParseHexColor(hex, 100);
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}

/// <summary>
/// ViewModel powering the unified Device Configurator &amp; Named Profiles Studio.
/// </summary>
public sealed class DeviceControlViewModel : ObservableObject, IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly DeviceControlService _controlService;
    private readonly Dispatcher _dispatcher;

    private bool _isLoadingSelection;
    private UserProfile? _selectedProfile;
    private ConfigurableDeviceItemViewModel? _selectedDevice;
    private string _newProfileName = string.Empty;
    private string _statusMessage = string.Empty;
    private bool _hasStatusMessage;

    // Mouse editing state
    private int _dpi = 800;
    private int _pollingRateHz = 1000;
    private int _windowsPointerSpeed = 10;
    private bool _enhancePointerPrecision;
    private int _scrollLines = 3;
    private int _scrollChars = 3;
    private bool _scrollInactiveWindows = true;
    private bool _swapMouseButtons;
    private int _doubleClickTimeMs = 500;
    private int _mouseHoverTimeMs = 400;
    private bool _snapToDefaultButton;
    private bool _mouseSonar;
    private bool _mouseVanish;
    private bool _mouseClickLock;
    private int _mouseTrails;

    // Keyboard editing state
    private int _keyRepeatSpeed = 31;
    private int _keyRepeatDelay = 1;
    private int _newRemapSourceVk = 0x14; // Caps Lock
    private RemapActionKind _newRemapAction = RemapActionKind.Key;
    private int _newRemapTargetVk = 0x1B; // Esc

    // RGB editing state
    private RgbEffectMode _rgbMode = RgbEffectMode.Static;
    private string _rgbColorHex = "#00A8FF";
    private int _rgbBrightness = 100;
    private int _rgbSpeed = 50;
    private bool _lockRgbInGames = true;

    public ObservableCollection<UserProfile> Profiles { get; } = new();
    public ObservableCollection<ConfigurableDeviceItemViewModel> Devices { get; } = new();
    public ObservableCollection<KeyRemapRuleViewModel> KeyRemaps { get; } = new();
    public ObservableCollection<MouseButtonRemapViewModel> MouseButtonRemaps { get; } = new();
    public ObservableCollection<int> SupportedPollingRates { get; } = new();
    public ObservableCollection<int> DpiQuickPresets { get; } = new();
    public GamepadCalibrationViewModel GamepadCalibration { get; }

    public IReadOnlyList<KeyOption> AvailableKeys => VirtualKeyCatalog.CommonKeys;
    public IReadOnlyList<ActionOption> AvailableActions => VirtualKeyCatalog.RemapActions;

    public IReadOnlyList<ChoiceItem<RgbEffectMode>> RgbModeChoices { get; } =
    [
        new(UiText.Get("Статичный цвет"), RgbEffectMode.Static),
        new(UiText.Get("Дыхание"), RgbEffectMode.Breathing),
        new(UiText.Get("Переливание RGB"), RgbEffectMode.ColorCycle),
        new(UiText.Get("Выключена"), RgbEffectMode.Off)
    ];

    public IReadOnlyList<ChoiceItem<RgbEffectMode>> LightbarModeChoices { get; } =
    [
        new(UiText.Get("Статичный цвет"), RgbEffectMode.Static),
        new(UiText.Get("Выключена"), RgbEffectMode.Off)
    ];

    public IReadOnlyList<ColorSwatchOption> ColorSwatches { get; } =
    [
        new(UiText.Get("Голубой"), "#00A8FF"),
        new(UiText.Get("Изумрудный"), "#10B981"),
        new(UiText.Get("Фиолетовый"), "#8B5CF6"),
        new(UiText.Get("Красный"), "#EF4444"),
        new(UiText.Get("Янтарный"), "#F59E0B"),
        new(UiText.Get("Розовый"), "#EC4899"),
        new(UiText.Get("Бирюзовый"), "#06B6D4"),
        new(UiText.Get("Белый"), "#FFFFFF")
    ];

    public RelayCommand CreateProfileCommand { get; }
    public RelayCommand DuplicateProfileCommand { get; }
    public RelayCommand RenameProfileCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }
    public RelayCommand ApplyDeviceSettingsCommand { get; }
    public RelayCommand RefreshDevicesCommand { get; }
    public RelayCommand SetDpiPresetCommand { get; }
    public RelayCommand ApplyMouseEsportsPresetCommand { get; }
    public RelayCommand ApplyMouseComfortPresetCommand { get; }
    public RelayCommand SelectColorSwatchCommand { get; }
    public RelayCommand AddKeyRemapCommand { get; }
    public RelayCommand RemoveKeyRemapCommand { get; }
    public RelayCommand TestRumbleCommand { get; }

    public UserProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (SetProperty(ref _selectedProfile, value) && value is not null && !_isLoadingSelection)
            {
                _ = SwitchProfileAsync(value.Id);
            }
            OnPropertyChanged(nameof(CanDeleteSelectedProfile));
        }
    }

    public bool CanDeleteSelectedProfile => Profiles.Count > 1;

    public string NewProfileName
    {
        get => _newProfileName;
        set => SetProperty(ref _newProfileName, value);
    }

    public bool AutoApplyProfileOnConnect
    {
        get => _settingsService.Current.AutoApplyProfileOnConnect;
        set
        {
            if (_settingsService.Current.AutoApplyProfileOnConnect == value) return;
            _settingsService.Update(s => s.AutoApplyProfileOnConnect = value);
            OnPropertyChanged();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
                HasStatusMessage = !string.IsNullOrWhiteSpace(value);
        }
    }

    public bool HasStatusMessage
    {
        get => _hasStatusMessage;
        private set => SetProperty(ref _hasStatusMessage, value);
    }

    public ConfigurableDeviceItemViewModel? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (SetProperty(ref _selectedDevice, value))
            {
                LoadSelectedDeviceConfig();
                NotifyCapabilityProperties();
            }
        }
    }

    public bool HasSelectedDevice => _selectedDevice is not null;
    public bool HasNoSelectedDevice => _selectedDevice is null;

    // Capabilities of selected device
    private DeviceControlCapabilities? Caps => _selectedDevice?.Model.Capabilities;
    public bool SupportsHardwareDpi => Caps?.SupportsHardwareDpi ?? false;
    public bool SupportsHardwarePollingRate => Caps?.SupportsHardwarePollingRate ?? false;
    public bool SupportsWindowsPointer => Caps?.SupportsWindowsPointer ?? false;
    public bool SupportsMouseButtonRemap => Caps?.SupportsMouseButtonRemap ?? false;
    public bool SupportsKeyRemap => Caps?.SupportsKeyRemap ?? false;
    public bool SupportsKeyboardRepeat => Caps?.SupportsKeyboardRepeat ?? false;
    public bool SupportsHardwareRgb => Caps?.SupportsHardwareRgb ?? false;
    public bool SupportsRgbEffects => Caps?.SupportsRgbEffects ?? false;
    public bool SupportsGamepadRumble => Caps?.SupportsGamepadRumble ?? false;
    public bool SupportsGamepadCalibration => Caps?.SupportsGamepadCalibration ?? false;
    public string GamepadRumbleSubtitle => Caps?.SupportsPlayStationHardwareCalibration == true
        ? UiText.Get("Проверка моторов вибрации DualShock 4 / DualSense")
        : UiText.Get("Проверка моторов вибрации Xbox / XInput (беспроводной и USB)");
    public bool ShowRgbNotSupportedHint => _selectedDevice is not null && !SupportsHardwareRgb &&
                                           _selectedDevice.Model.DeviceType is DeviceType.Keyboard or DeviceType.Mouse;
    public string RgbBackendLabel => Caps?.RgbBackendLabel ?? string.Empty;
    public IReadOnlyList<ChoiceItem<RgbEffectMode>> ActiveRgbModeChoices => SupportsRgbEffects ? RgbModeChoices : LightbarModeChoices;

    public int MinDpi => Caps?.MinDpi ?? 200;
    public int MaxDpi => Caps?.MaxDpi ?? 12000;
    public int DpiStep => Math.Max(1, Caps?.DpiStep ?? 50);

    // Mouse properties
    public int Dpi
    {
        get => _dpi;
        set
        {
            int v = Caps is not null ? Caps.ClampDpi(value) : Math.Clamp(value, 100, 30000);
            if (SetProperty(ref _dpi, v))
            {
                OnPropertyChanged(nameof(DpiDisplay));
                if (!_isLoadingSelection) SaveCurrentDeviceConfigToActiveProfile();
            }
        }
    }

    public string DpiDisplay => $"{_dpi} DPI";

    public int PollingRateHz
    {
        get => _pollingRateHz;
        set
        {
            if (SetProperty(ref _pollingRateHz, value) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public int WindowsPointerSpeed
    {
        get => _windowsPointerSpeed;
        set
        {
            int clamped = Math.Clamp(value, 1, 20);
            if (SetProperty(ref _windowsPointerSpeed, clamped) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public bool EnhancePointerPrecision
    {
        get => _enhancePointerPrecision;
        set
        {
            if (SetProperty(ref _enhancePointerPrecision, value) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public int ScrollLines
    {
        get => _scrollLines;
        set
        {
            int clamped = Math.Clamp(value, 1, 15);
            if (SetProperty(ref _scrollLines, clamped) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public int ScrollChars
    {
        get => _scrollChars;
        set
        {
            int clamped = Math.Clamp(value, 1, 15);
            if (SetProperty(ref _scrollChars, clamped) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public bool ScrollInactiveWindows
    {
        get => _scrollInactiveWindows;
        set
        {
            if (SetProperty(ref _scrollInactiveWindows, value) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public bool SwapMouseButtons
    {
        get => _swapMouseButtons;
        set
        {
            if (SetProperty(ref _swapMouseButtons, value) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public int DoubleClickTimeMs
    {
        get => _doubleClickTimeMs;
        set
        {
            int clamped = Math.Clamp(value, 200, 900);
            if (SetProperty(ref _doubleClickTimeMs, clamped))
            {
                OnPropertyChanged(nameof(DoubleClickTimeDisplay));
                if (!_isLoadingSelection) SaveCurrentDeviceConfigToActiveProfile();
            }
        }
    }

    public string DoubleClickTimeDisplay => UiText.Format("{0} мс", _doubleClickTimeMs);

    public int MouseHoverTimeMs
    {
        get => _mouseHoverTimeMs;
        set
        {
            int clamped = Math.Clamp(value, 50, 800);
            if (SetProperty(ref _mouseHoverTimeMs, clamped))
            {
                OnPropertyChanged(nameof(MouseHoverTimeDisplay));
                if (!_isLoadingSelection) SaveCurrentDeviceConfigToActiveProfile();
            }
        }
    }

    public string MouseHoverTimeDisplay => UiText.Format("{0} мс", _mouseHoverTimeMs);

    public bool SnapToDefaultButton
    {
        get => _snapToDefaultButton;
        set
        {
            if (SetProperty(ref _snapToDefaultButton, value) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public bool MouseSonar
    {
        get => _mouseSonar;
        set
        {
            if (SetProperty(ref _mouseSonar, value) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public bool MouseVanish
    {
        get => _mouseVanish;
        set
        {
            if (SetProperty(ref _mouseVanish, value) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public bool MouseClickLock
    {
        get => _mouseClickLock;
        set
        {
            if (SetProperty(ref _mouseClickLock, value) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public int MouseTrails
    {
        get => _mouseTrails;
        set
        {
            int clamped = value <= 1 ? 0 : Math.Clamp(value, 2, 7);
            if (SetProperty(ref _mouseTrails, clamped))
            {
                OnPropertyChanged(nameof(MouseTrailsDisplay));
                if (!_isLoadingSelection) SaveCurrentDeviceConfigToActiveProfile();
            }
        }
    }

    public string MouseTrailsDisplay => _mouseTrails == 0 ? UiText.Get("Выкл") : $"{_mouseTrails}";

    // Keyboard properties
    public int KeyRepeatSpeed
    {
        get => _keyRepeatSpeed;
        set
        {
            int clamped = Math.Clamp(value, 0, 31);
            if (SetProperty(ref _keyRepeatSpeed, clamped) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public int KeyRepeatDelay
    {
        get => _keyRepeatDelay;
        set
        {
            int clamped = Math.Clamp(value, 0, 3);
            if (SetProperty(ref _keyRepeatDelay, clamped) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public int NewRemapSourceVk
    {
        get => _newRemapSourceVk;
        set => SetProperty(ref _newRemapSourceVk, value);
    }

    public RemapActionKind NewRemapAction
    {
        get => _newRemapAction;
        set
        {
            if (SetProperty(ref _newRemapAction, value))
                OnPropertyChanged(nameof(NewRemapNeedsTargetKey));
        }
    }

    public bool NewRemapNeedsTargetKey => _newRemapAction == RemapActionKind.Key;

    public int NewRemapTargetVk
    {
        get => _newRemapTargetVk;
        set => SetProperty(ref _newRemapTargetVk, value);
    }

    public bool HasKeyRemaps => KeyRemaps.Count > 0;

    // RGB properties
    public RgbEffectMode RgbMode
    {
        get => _rgbMode;
        set
        {
            if (SetProperty(ref _rgbMode, value))
            {
                OnPropertyChanged(nameof(ShowRgbColorControls));
                OnPropertyChanged(nameof(ShowRgbSpeedControl));
                if (!_isLoadingSelection) SaveCurrentDeviceConfigToActiveProfile();
            }
        }
    }

    public bool ShowRgbColorControls => _rgbMode is RgbEffectMode.Static or RgbEffectMode.Breathing;
    public bool ShowRgbSpeedControl => SupportsRgbEffects && _rgbMode is RgbEffectMode.Breathing or RgbEffectMode.ColorCycle;
    public bool ShowLockRgbInGamesOption => _selectedDevice?.Model.Capabilities.SupportsPlayStationHardwareCalibration ?? false;

    public bool LockRgbInGames
    {
        get => _lockRgbInGames;
        set
        {
            if (SetProperty(ref _lockRgbInGames, value) && !_isLoadingSelection)
            {
                SaveCurrentDeviceConfigToActiveProfile();
                _ = ApplyCurrentDeviceAsync();
            }
        }
    }

    public string RgbColorHex
    {
        get => _rgbColorHex;
        set
        {
            if (SetProperty(ref _rgbColorHex, value))
            {
                OnPropertyChanged(nameof(RgbPreviewBrush));
                if (!_isLoadingSelection) SaveCurrentDeviceConfigToActiveProfile();
            }
        }
    }

    public SolidColorBrush RgbPreviewBrush
    {
        get
        {
            var (r, g, b) = LogitechHidppControlBackend.ParseHexColor(_rgbColorHex, 100);
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }
    }

    public int RgbBrightness
    {
        get => _rgbBrightness;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _rgbBrightness, clamped) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public int RgbSpeed
    {
        get => _rgbSpeed;
        set
        {
            int clamped = Math.Clamp(value, 1, 100);
            if (SetProperty(ref _rgbSpeed, clamped) && !_isLoadingSelection)
                SaveCurrentDeviceConfigToActiveProfile();
        }
    }

    public DeviceControlViewModel(
        SettingsService settingsService,
        DeviceControlService controlService,
        Dispatcher dispatcher)
    {
        _settingsService = settingsService;
        _controlService = controlService;
        _dispatcher = dispatcher;

        GamepadCalibration = new GamepadCalibrationViewModel(
            dispatcher,
            OnGamepadCalibrationSaved,
            ShowStatus);

        CreateProfileCommand = new RelayCommand(ExecuteCreateProfile);
        DuplicateProfileCommand = new RelayCommand(ExecuteDuplicateProfile);
        RenameProfileCommand = new RelayCommand(ExecuteRenameProfile);
        DeleteProfileCommand = new RelayCommand(ExecuteDeleteProfile);
        ApplyDeviceSettingsCommand = new RelayCommand(async () => await ApplyCurrentDeviceAsync());
        RefreshDevicesCommand = new RelayCommand(async () => await _controlService.RefreshConfigurableDevicesAsync());
        SetDpiPresetCommand = new RelayCommand(async p =>
        {
            if (p is int preset)
            {
                Dpi = preset;
                await ApplyCurrentDeviceAsync();
            }
        });
        ApplyMouseEsportsPresetCommand = new RelayCommand(async () =>
        {
            WindowsPointerSpeed = 10;
            EnhancePointerPrecision = false;
            DoubleClickTimeMs = 350;
            MouseTrails = 0;
            SnapToDefaultButton = false;
            ScrollInactiveWindows = true;
            await ApplyCurrentDeviceAsync();
            ShowStatus(UiText.Get("Применён пресет «Киберспорт / FPS» (1:1 без ускорения)"));
        });
        ApplyMouseComfortPresetCommand = new RelayCommand(async () =>
        {
            WindowsPointerSpeed = 11;
            ScrollLines = 4;
            ScrollChars = 4;
            DoubleClickTimeMs = 500;
            ScrollInactiveWindows = true;
            MouseSonar = true;
            MouseVanish = true;
            MouseTrails = 0;
            await ApplyCurrentDeviceAsync();
            ShowStatus(UiText.Get("Применён пресет «Работа и комфорт»"));
        });
        SelectColorSwatchCommand = new RelayCommand(async p =>
        {
            if (p is string hex)
            {
                RgbColorHex = hex;
                if (RgbMode == RgbEffectMode.Off) RgbMode = RgbEffectMode.Static;
                await ApplyCurrentDeviceAsync();
            }
        });
        AddKeyRemapCommand = new RelayCommand(ExecuteAddKeyRemap);
        RemoveKeyRemapCommand = new RelayCommand(ExecuteRemoveKeyRemap);
        TestRumbleCommand = new RelayCommand(async () =>
        {
            if (_selectedDevice is null) return;
            bool ok = await _controlService.TestGamepadRumbleAsync(_selectedDevice.Model);
            ShowStatus(ok ? UiText.Get("Тест вибрации выполнен") : UiText.Get("Подключите контроллер для теста вибрации"));
        });

        _controlService.ConfigurableDevicesChanged += OnConfigurableDevicesChanged;
        _controlService.ActiveProfileChanged += OnActiveProfileChanged;

        ReloadProfilesList();
        RebuildDevicesList(_controlService.CurrentDevices);
    }

    public void SetLivePollingActive(bool active)
    {
        GamepadCalibration.SetLivePollingAllowed(active);
    }

    private void OnGamepadCalibrationSaved(GamepadCalibrationSettings calibration)
    {
        if (_selectedDevice is null || _isLoadingSelection)
            return;

        _settingsService.Update(s =>
        {
            var active = s.GetActiveProfile();
            var cfg = active.GetOrCreateDeviceConfig(_selectedDevice.Id);
            cfg.GamepadCalibration = calibration.Clone();
        });
    }

    public void SelectDeviceById(string deviceId)
    {
        var match = Devices.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            SelectedDevice = match;
        }
    }

    public async Task SwitchProfileAsync(string profileId)
    {
        var msg = await _controlService.SwitchActiveProfileAsync(profileId);
        await _dispatcher.InvokeAsync(() =>
        {
            ReloadProfilesList();
            LoadSelectedDeviceConfig();
            ShowStatus(msg);
        });
    }

    private void ExecuteCreateProfile()
    {
        var name = string.IsNullOrWhiteSpace(NewProfileName)
            ? UiText.Format("Профиль {0}", Profiles.Count + 1)
            : NewProfileName.Trim();

        var created = _controlService.CreateProfile(name);
        NewProfileName = string.Empty;
        ReloadProfilesList();
        LoadSelectedDeviceConfig();
        ShowStatus(UiText.Format("Создан профиль «{0}»", created.Name));
    }

    private void ExecuteDuplicateProfile()
    {
        if (SelectedProfile is null) return;
        var name = string.IsNullOrWhiteSpace(NewProfileName)
            ? UiText.Format("{0} (копия)", SelectedProfile.Name)
            : NewProfileName.Trim();

        var created = _controlService.CreateProfile(name, cloneFrom: SelectedProfile);
        NewProfileName = string.Empty;
        ReloadProfilesList();
        LoadSelectedDeviceConfig();
        ShowStatus(UiText.Format("Профиль скопирован как «{0}»", created.Name));
    }

    private void ExecuteRenameProfile()
    {
        if (SelectedProfile is null || string.IsNullOrWhiteSpace(NewProfileName))
        {
            ShowStatus(UiText.Get("Введите новое имя профиля в поле слева"));
            return;
        }

        string newName = NewProfileName.Trim();
        _controlService.RenameProfile(SelectedProfile.Id, newName);
        NewProfileName = string.Empty;
        ReloadProfilesList();
        ShowStatus(UiText.Format("Профиль переименован в «{0}»", newName));
    }

    private void ExecuteDeleteProfile()
    {
        if (SelectedProfile is null) return;
        string oldName = SelectedProfile.Name;
        if (_controlService.DeleteProfile(SelectedProfile.Id))
        {
            ReloadProfilesList();
            LoadSelectedDeviceConfig();
            ShowStatus(UiText.Format("Профиль «{0}» удалён", oldName));
        }
    }

    private void ExecuteAddKeyRemap()
    {
        if (_selectedDevice is null) return;

        // Avoid duplicate source key entry
        var existing = KeyRemaps.FirstOrDefault(r => r.Model.SourceVirtualKey == NewRemapSourceVk);
        if (existing is not null)
            KeyRemaps.Remove(existing);

        var rule = new KeyRemapRule
        {
            SourceVirtualKey = NewRemapSourceVk,
            ActionKind = NewRemapAction,
            TargetVirtualKey = NewRemapTargetVk,
            IsEnabled = true
        };

        KeyRemaps.Add(new KeyRemapRuleViewModel(rule, OnRemapRuleChanged));
        OnPropertyChanged(nameof(HasKeyRemaps));
        SaveAndApplyRemaps();
        ShowStatus(UiText.Format("Назначено: {0} → {1}", VirtualKeyCatalog.GetKeyName(rule.SourceVirtualKey), VirtualKeyCatalog.GetActionDescription(rule.ActionKind, rule.TargetVirtualKey)));
    }

    private void ExecuteRemoveKeyRemap(object? param)
    {
        if (param is KeyRemapRuleViewModel vm)
        {
            KeyRemaps.Remove(vm);
            OnPropertyChanged(nameof(HasKeyRemaps));
            SaveAndApplyRemaps();
            ShowStatus(UiText.Get("Переназначение удалено"));
        }
    }

    private void OnRemapRuleChanged()
    {
        if (_isLoadingSelection) return;
        SaveAndApplyRemaps();
    }

    private void SaveAndApplyRemaps()
    {
        if (_selectedDevice is null) return;
        var cfg = BuildConfigFromFields();
        _ = _controlService.ApplySingleDeviceConfigAsync(_selectedDevice.Model, cfg);
    }

    private async Task ApplyCurrentDeviceAsync()
    {
        if (_selectedDevice is null) return;
        var cfg = BuildConfigFromFields();
        var (ok, msg) = await _controlService.ApplySingleDeviceConfigAsync(_selectedDevice.Model, cfg);
        ShowStatus(ok ? msg : UiText.Format("Внимание: {0}", msg));
    }

    private void SaveCurrentDeviceConfigToActiveProfile()
    {
        if (_selectedDevice is null) return;
        var cfg = BuildConfigFromFields();
        _settingsService.Update(s =>
        {
            var active = s.GetActiveProfile();
            active.DeviceConfigs[_selectedDevice.Id] = cfg;
        });
    }

    private DeviceConfigSettings BuildConfigFromFields()
    {
        var cfg = new DeviceConfigSettings();

        if (SupportsHardwareDpi) cfg.Dpi = Dpi;
        if (SupportsHardwarePollingRate) cfg.PollingRateHz = PollingRateHz;

        if (SupportsWindowsPointer)
        {
            cfg.WindowsPointerSpeed = WindowsPointerSpeed;
            cfg.EnhancePointerPrecision = EnhancePointerPrecision;
            cfg.ScrollLines = ScrollLines;
            cfg.ScrollChars = ScrollChars;
            cfg.ScrollInactiveWindows = ScrollInactiveWindows;
            cfg.SwapMouseButtons = SwapMouseButtons;
            cfg.DoubleClickTimeMs = DoubleClickTimeMs;
            cfg.MouseHoverTimeMs = MouseHoverTimeMs;
            cfg.SnapToDefaultButton = SnapToDefaultButton;
            cfg.MouseSonar = MouseSonar;
            cfg.MouseVanish = MouseVanish;
            cfg.MouseClickLock = MouseClickLock;
            cfg.MouseTrails = MouseTrails;
        }

        if (SupportsMouseButtonRemap)
        {
            cfg.MouseButtonRemaps = MouseButtonRemaps
                .Where(m => m.IsEnabled)
                .Select(m => m.ToModel())
                .ToList();
        }

        if (SupportsKeyboardRepeat)
        {
            cfg.KeyRepeatSpeed = KeyRepeatSpeed;
            cfg.KeyRepeatDelay = KeyRepeatDelay;
        }

        if (SupportsKeyRemap)
        {
            cfg.KeyRemaps = KeyRemaps.Select(k => k.Model.Clone()).ToList();
        }

        if (SupportsHardwareRgb)
        {
            cfg.RgbConfigured = true;
            cfg.RgbMode = RgbMode;
            cfg.RgbColorHex = RgbColorHex;
            cfg.RgbBrightness = RgbBrightness;
            cfg.RgbSpeed = RgbSpeed;
            cfg.LockRgbInGames = LockRgbInGames;
        }

        if (SupportsGamepadCalibration)
        {
            cfg.GamepadCalibration = GamepadCalibration.ExportSettings();
        }

        return cfg;
    }

    private void LoadSelectedDeviceConfig()
    {
        _isLoadingSelection = true;
        try
        {
            KeyRemaps.Clear();
            MouseButtonRemaps.Clear();
            SupportedPollingRates.Clear();
            DpiQuickPresets.Clear();

            if (_selectedDevice is null)
            {
                GamepadCalibration.BindDevice(null, null);
                OnPropertyChanged(nameof(HasKeyRemaps));
                return;
            }

            var caps = _selectedDevice.Model.Capabilities;
            var profile = _controlService.ActiveProfile;
            profile.DeviceConfigs.TryGetValue(_selectedDevice.Id, out var saved);
            var winState = WindowsInputSettingsBackend.ReadCurrent();

            // Mouse DPI
            if (caps.SupportsHardwareDpi)
            {
                int initialDpi = saved?.Dpi ?? caps.CurrentHardwareDpi ?? 800;
                _dpi = caps.ClampDpi(initialDpi);

                int[] standardPresets = [400, 800, 1200, 1600, 2400, 3200];
                foreach (int p in standardPresets)
                {
                    if (p >= caps.MinDpi && p <= caps.MaxDpi)
                        DpiQuickPresets.Add(caps.ClampDpi(p));
                }
            }

            // Mouse Polling Rate
            if (caps.SupportsHardwarePollingRate)
            {
                foreach (var r in caps.SupportedPollingRatesHz)
                    SupportedPollingRates.Add(r);
                _pollingRateHz = saved?.PollingRateHz ?? caps.CurrentPollingRateHz ?? SupportedPollingRates.LastOrDefault(1000);
            }

            // Windows Pointer Settings
            _windowsPointerSpeed = saved?.WindowsPointerSpeed ?? winState.PointerSpeed;
            _enhancePointerPrecision = saved?.EnhancePointerPrecision ?? winState.EnhancePointerPrecision;
            _scrollLines = saved?.ScrollLines ?? winState.ScrollLines;
            _scrollChars = saved?.ScrollChars ?? winState.ScrollChars;
            _scrollInactiveWindows = saved?.ScrollInactiveWindows ?? winState.ScrollInactiveWindows;
            _swapMouseButtons = saved?.SwapMouseButtons ?? winState.SwapMouseButtons;
            _doubleClickTimeMs = saved?.DoubleClickTimeMs ?? winState.DoubleClickTimeMs;
            _mouseHoverTimeMs = saved?.MouseHoverTimeMs ?? winState.MouseHoverTimeMs;
            _snapToDefaultButton = saved?.SnapToDefaultButton ?? winState.SnapToDefaultButton;
            _mouseSonar = saved?.MouseSonar ?? winState.MouseSonar;
            _mouseVanish = saved?.MouseVanish ?? winState.MouseVanish;
            _mouseClickLock = saved?.MouseClickLock ?? winState.MouseClickLock;
            _mouseTrails = saved?.MouseTrails ?? winState.MouseTrails;

            // Mouse Side Button Remaps
            if (caps.SupportsMouseButtonRemap)
            {
                foreach (var src in new[] { MouseRemapSource.XButton1, MouseRemapSource.XButton2, MouseRemapSource.MiddleButton })
                {
                    var existing = saved?.MouseButtonRemaps.FirstOrDefault(m => m.SourceButton == src);
                    MouseButtonRemaps.Add(new MouseButtonRemapViewModel(src, existing, OnRemapRuleChanged));
                }
            }

            // Keyboard Repeat & Key Remaps
            _keyRepeatSpeed = saved?.KeyRepeatSpeed ?? winState.KeyboardSpeed;
            _keyRepeatDelay = saved?.KeyRepeatDelay ?? winState.KeyboardDelay;

            if (saved?.KeyRemaps is not null)
            {
                foreach (var r in saved.KeyRemaps)
                    KeyRemaps.Add(new KeyRemapRuleViewModel(r.Clone(), OnRemapRuleChanged));
            }

            // RGB
            _rgbMode = saved is { RgbConfigured: true } ? saved.RgbMode : RgbEffectMode.Static;
            _rgbColorHex = saved is { RgbConfigured: true } && !string.IsNullOrWhiteSpace(saved.RgbColorHex) ? saved.RgbColorHex : "#00A8FF";
            _rgbBrightness = saved is { RgbConfigured: true } ? saved.RgbBrightness : 100;
            _rgbSpeed = saved is { RgbConfigured: true } ? saved.RgbSpeed : 50;
            _lockRgbInGames = saved is { RgbConfigured: true } ? saved.LockRgbInGames : true;

            // Universal Gamepad Stick Calibration
            GamepadCalibration.BindDevice(_selectedDevice.Model, saved?.GamepadCalibration);

            OnPropertyChanged(nameof(Dpi));
            OnPropertyChanged(nameof(DpiDisplay));
            OnPropertyChanged(nameof(PollingRateHz));
            OnPropertyChanged(nameof(WindowsPointerSpeed));
            OnPropertyChanged(nameof(EnhancePointerPrecision));
            OnPropertyChanged(nameof(ScrollLines));
            OnPropertyChanged(nameof(ScrollChars));
            OnPropertyChanged(nameof(ScrollInactiveWindows));
            OnPropertyChanged(nameof(SwapMouseButtons));
            OnPropertyChanged(nameof(DoubleClickTimeMs));
            OnPropertyChanged(nameof(DoubleClickTimeDisplay));
            OnPropertyChanged(nameof(MouseHoverTimeMs));
            OnPropertyChanged(nameof(MouseHoverTimeDisplay));
            OnPropertyChanged(nameof(SnapToDefaultButton));
            OnPropertyChanged(nameof(MouseSonar));
            OnPropertyChanged(nameof(MouseVanish));
            OnPropertyChanged(nameof(MouseClickLock));
            OnPropertyChanged(nameof(MouseTrails));
            OnPropertyChanged(nameof(MouseTrailsDisplay));
            OnPropertyChanged(nameof(KeyRepeatSpeed));
            OnPropertyChanged(nameof(KeyRepeatDelay));
            OnPropertyChanged(nameof(HasKeyRemaps));
            OnPropertyChanged(nameof(RgbMode));
            OnPropertyChanged(nameof(ShowRgbColorControls));
            OnPropertyChanged(nameof(ShowRgbSpeedControl));
            OnPropertyChanged(nameof(RgbColorHex));
            OnPropertyChanged(nameof(RgbPreviewBrush));
            OnPropertyChanged(nameof(RgbBrightness));
            OnPropertyChanged(nameof(RgbSpeed));
            OnPropertyChanged(nameof(LockRgbInGames));
            OnPropertyChanged(nameof(ShowLockRgbInGamesOption));
        }
        finally
        {
            _isLoadingSelection = false;
        }
    }

    private void NotifyCapabilityProperties()
    {
        OnPropertyChanged(nameof(HasSelectedDevice));
        OnPropertyChanged(nameof(HasNoSelectedDevice));
        OnPropertyChanged(nameof(SupportsHardwareDpi));
        OnPropertyChanged(nameof(SupportsHardwarePollingRate));
        OnPropertyChanged(nameof(SupportsWindowsPointer));
        OnPropertyChanged(nameof(SupportsMouseButtonRemap));
        OnPropertyChanged(nameof(SupportsKeyRemap));
        OnPropertyChanged(nameof(SupportsKeyboardRepeat));
        OnPropertyChanged(nameof(SupportsHardwareRgb));
        OnPropertyChanged(nameof(SupportsRgbEffects));
        OnPropertyChanged(nameof(ShowLockRgbInGamesOption));
        OnPropertyChanged(nameof(SupportsGamepadRumble));
        OnPropertyChanged(nameof(SupportsGamepadCalibration));
        OnPropertyChanged(nameof(GamepadRumbleSubtitle));
        OnPropertyChanged(nameof(ShowRgbNotSupportedHint));
        OnPropertyChanged(nameof(RgbBackendLabel));
        OnPropertyChanged(nameof(ActiveRgbModeChoices));
        OnPropertyChanged(nameof(MinDpi));
        OnPropertyChanged(nameof(MaxDpi));
        OnPropertyChanged(nameof(DpiStep));
    }

    private void ReloadProfilesList()
    {
        _isLoadingSelection = true;
        try
        {
            Profiles.Clear();
            foreach (var p in _controlService.AllProfiles)
                Profiles.Add(p);

            var active = _controlService.ActiveProfile;
            _selectedProfile = Profiles.FirstOrDefault(p => string.Equals(p.Id, active.Id, StringComparison.OrdinalIgnoreCase)) ?? Profiles.FirstOrDefault();
            OnPropertyChanged(nameof(SelectedProfile));
            OnPropertyChanged(nameof(CanDeleteSelectedProfile));
        }
        finally
        {
            _isLoadingSelection = false;
        }
    }

    private void RebuildDevicesList(IReadOnlyList<ConfigurableDevice> devices)
    {
        string? prevId = _selectedDevice?.Id;
        Devices.Clear();
        foreach (var d in devices)
            Devices.Add(new ConfigurableDeviceItemViewModel(d));

        var restored = prevId is not null
            ? Devices.FirstOrDefault(d => string.Equals(d.Id, prevId, StringComparison.OrdinalIgnoreCase))
            : null;

        SelectedDevice = restored ?? Devices.FirstOrDefault();
    }

    private void ShowStatus(string message)
    {
        StatusMessage = message;
    }

    private void OnConfigurableDevicesChanged(object? sender, IReadOnlyList<ConfigurableDevice> devices)
    {
        _dispatcher.BeginInvoke(() => RebuildDevicesList(devices));
    }

    private void OnActiveProfileChanged(object? sender, UserProfile profile)
    {
        _dispatcher.BeginInvoke(() =>
        {
            ReloadProfilesList();
            LoadSelectedDeviceConfig();
        });
    }

    public void Dispose()
    {
        _controlService.ConfigurableDevicesChanged -= OnConfigurableDevicesChanged;
        _controlService.ActiveProfileChanged -= OnActiveProfileChanged;
        GamepadCalibration.Dispose();
    }
}
