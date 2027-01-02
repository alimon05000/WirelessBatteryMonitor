using WirelessBatteryMonitor.Localization;
using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.PcRgb;

namespace WirelessBatteryMonitor.ViewModels;

public sealed class RgbPreviewLedViewModel : ObservableObject
{
    public SolidColorBrush Brush { get; } = new(Colors.DeepSkyBlue);
}

public sealed class RgbSwatchViewModel(string hex)
{
    public string Hex { get; } = hex;
    public SolidColorBrush Brush { get; } = CreateFrozenBrush(hex);

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var c = PcRgbColor.FromHex(hex, PcRgbColor.Cyan).ToMediaColor();
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public sealed class RgbEffectCardViewModel : ObservableObject
{
    private bool _isSelected;

    public RgbEffectCardViewModel(PcRgbEffectDescriptor descriptor)
    {
        Descriptor = descriptor;
    }

    public PcRgbEffectDescriptor Descriptor { get; }
    public PcRgbEffectType Effect => Descriptor.Effect;
    public string DisplayName => Descriptor.DisplayName;
    public string Description => Descriptor.Description;
    public string Glyph => Descriptor.Glyph;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class RgbPresetCardViewModel : ObservableObject
{
    public RgbPresetCardViewModel(PcRgbPreset preset)
    {
        Preset = preset;
        PrimaryBrush = MakeBrush(preset.Config.PrimaryColorHex);
        SecondaryBrush = MakeBrush(preset.Config.SecondaryColorHex);
    }

    public PcRgbPreset Preset { get; }
    public string Id => Preset.Id;
    public string Name => Preset.Name;
    public string Badge => string.IsNullOrWhiteSpace(Preset.Badge)
        ? PcRgbCatalog.GetEffectDescriptor(Preset.Config.Effect).DisplayName
        : Preset.Badge;
    public bool IsCustom => !Preset.IsBuiltIn;
    public SolidColorBrush PrimaryBrush { get; }
    public SolidColorBrush SecondaryBrush { get; }

    private static SolidColorBrush MakeBrush(string hex)
    {
        var b = new SolidColorBrush(PcRgbColor.FromHex(hex, PcRgbColor.Cyan).ToMediaColor());
        b.Freeze();
        return b;
    }
}

public sealed class RgbZoneItemViewModel : ObservableObject
{
    private readonly Func<int, int, Task> _applyResizeAsync;
    private int _requestedLedCount;
    private bool _isApplying;

    public RgbZoneItemViewModel(PcRgbZoneInfo zone, Func<int, int, Task> applyResizeAsync)
    {
        Zone = zone;
        _applyResizeAsync = applyResizeAsync;
        _requestedLedCount = Math.Max(zone.LedCount, zone.LedsMin);
        ApplyResizeCommand = new RelayCommand(async () => await ApplyResizeAsync(), () => !_isApplying);
    }

    public PcRgbZoneInfo Zone { get; }
    public int ZoneIndex => Zone.Index;
    public string Name => Zone.Name;
    public int CurrentLedCount => Zone.LedCount;
    public int LedsMin => Math.Max(0, Zone.LedsMin);
    public int LedsMax => Math.Max(Math.Max(1, Zone.LedsMax), Zone.LedCount);
    public bool IsResizable => Zone.IsResizable;
    public string CountBadge => $"{Zone.LedCount} LED";

    public int RequestedLedCount
    {
        get => _requestedLedCount;
        set
        {
            int clamped = Math.Clamp(value, LedsMin, LedsMax);
            if (SetProperty(ref _requestedLedCount, clamped))
                OnPropertyChanged(nameof(HasPendingResize));
        }
    }

    public bool HasPendingResize => IsResizable && _requestedLedCount != Zone.LedCount;

    public bool IsApplying
    {
        get => _isApplying;
        private set
        {
            if (SetProperty(ref _isApplying, value))
                ApplyResizeCommand.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand ApplyResizeCommand { get; }

    private async Task ApplyResizeAsync()
    {
        if (!IsResizable || _isApplying) return;
        IsApplying = true;
        try
        {
            await _applyResizeAsync(Zone.Index, _requestedLedCount);
        }
        finally
        {
            IsApplying = false;
        }
    }
}

public sealed class RgbDeviceCardViewModel : ObservableObject
{
    private readonly PcRgbStudioService _studio;
    private readonly PcRgbDeviceOverride _override;
    private readonly Action<string> _onStatus;
    private int _selectedHardwareModeIndex;
    private bool _isBusy;

    public RgbDeviceCardViewModel(
        PcRgbDeviceDescriptor descriptor,
        PcRgbDeviceOverride deviceOverride,
        PcRgbStudioService studio,
        Action<string> onStatus)
    {
        Descriptor = descriptor;
        _override = deviceOverride;
        _studio = studio;
        _onStatus = onStatus;

        _selectedHardwareModeIndex = Math.Clamp(
            deviceOverride.CustomConfig.UseHardwareMode
                ? deviceOverride.CustomConfig.HardwareModeIndex
                : descriptor.ActiveHardwareModeIndex,
            0,
            Math.Max(0, descriptor.HardwareModes.Count - 1));

        EffectChoices = PcRgbCatalog.Effects
            .Select(e => new ChoiceItem<PcRgbEffectType>(e.DisplayName, e.Effect))
            .ToList();

        HardwareModeChoices = descriptor.HardwareModes
            .Select(m => new ChoiceItem<int>(m.Name, m.Index))
            .ToList();

        Zones = new ObservableCollection<RgbZoneItemViewModel>(
            descriptor.Zones.Select(z => new RgbZoneItemViewModel(z, ResizeZoneAsync)));

        QuickSwatches = PcRgbCatalog.QuickSwatches
            .Take(10)
            .Select(h => new RgbSwatchViewModel(h))
            .ToList();

        PickCustomColorCommand = new RelayCommand(p =>
        {
            if (p is string hex)
                CustomPrimaryHex = hex;
        });

        ApplyHardwareModeCommand = new RelayCommand(async () => await ApplyHardwareModeAsync(saveToFlash: false), () => !_isBusy && HasHardwareModes);
        SaveHardwareModeCommand = new RelayCommand(async () => await ApplyHardwareModeAsync(saveToFlash: true), () => !_isBusy && SupportsSaveToFlash);
    }

    public PcRgbDeviceDescriptor Descriptor { get; }
    public string Id => Descriptor.Id;
    public string Name => Descriptor.Name;
    public string Vendor => Descriptor.Vendor;
    public string CategoryLabel => PcRgbCatalog.GetCategoryLabel(Descriptor.Category);
    public string CategoryGlyph => PcRgbCatalog.GetCategoryGlyph(Descriptor.Category);
    public string BackendLabel => PcRgbCatalog.GetBackendLabel(Descriptor.Backend);
    public string LedCountLabel => $"{Descriptor.LedCount} LED";
    public string SubtitleLine => string.IsNullOrWhiteSpace(Vendor)
        ? $"{CategoryLabel} · {Descriptor.LedCount} LED"
        : $"{Vendor} · {CategoryLabel} · {Descriptor.LedCount} LED";

    public bool HasHardwareModes => Descriptor.SupportsHardwareModes && Descriptor.HardwareModes.Count > 0;
    public bool SupportsSaveToFlash => Descriptor.SupportsSaveToFlash;
    public bool HasResizableZones => Zones.Any(z => z.IsResizable);
    public bool ShowZonesSection => Zones.Count > 0 && (HasResizableZones || Zones.Count > 1);

    public IReadOnlyList<ChoiceItem<PcRgbEffectType>> EffectChoices { get; }
    public IReadOnlyList<ChoiceItem<int>> HardwareModeChoices { get; }
    public IReadOnlyList<RgbSwatchViewModel> QuickSwatches { get; }
    public ObservableCollection<RgbZoneItemViewModel> Zones { get; }

    public RelayCommand PickCustomColorCommand { get; }
    public RelayCommand ApplyHardwareModeCommand { get; }
    public RelayCommand SaveHardwareModeCommand { get; }

    public bool IsEnabled
    {
        get => _override.IsEnabled;
        set
        {
            if (_override.IsEnabled != value)
            {
                _override.IsEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ModeSummaryPill));
                _studio.NotifyConfigChanged();
            }
        }
    }

    public bool SyncWithMaster
    {
        get => _override.SyncWithMaster;
        set
        {
            if (_override.SyncWithMaster != value)
            {
                _override.SyncWithMaster = value;
                if (value)
                    _override.CustomConfig.UseHardwareMode = false;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsIndependent));
                OnPropertyChanged(nameof(ModeSummaryPill));
                _studio.NotifyConfigChanged();
            }
        }
    }

    public bool IsIndependent => !_override.SyncWithMaster;

    public string ModeSummaryPill
    {
        get
        {
            if (!_override.IsEnabled) return UiText.Get("Выкл");
            if (_override.SyncWithMaster) return UiText.Get("Синхр. с ПК");
            if (_override.CustomConfig.UseHardwareMode)
                return UiText.Format("Аппаратный: {0}", _override.CustomConfig.HardwareModeName);
            return PcRgbCatalog.GetEffectDescriptor(_override.CustomConfig.Effect).DisplayName;
        }
    }

    public PcRgbEffectType CustomEffect
    {
        get => _override.CustomConfig.Effect;
        set
        {
            if (_override.CustomConfig.Effect != value || _override.CustomConfig.UseHardwareMode)
            {
                _override.CustomConfig.Effect = value;
                _override.CustomConfig.UseHardwareMode = false;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ModeSummaryPill));
                _studio.NotifyConfigChanged();
            }
        }
    }

    public string CustomPrimaryHex
    {
        get => _override.CustomConfig.PrimaryColorHex;
        set
        {
            string normalized = PcRgbColor.FromHex(value, PcRgbColor.Cyan).ToHex();
            if (!string.Equals(_override.CustomConfig.PrimaryColorHex, normalized, StringComparison.OrdinalIgnoreCase))
            {
                _override.CustomConfig.PrimaryColorHex = normalized;
                _override.CustomConfig.UseHardwareMode = false;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CustomPrimaryBrush));
                _studio.NotifyConfigChanged();
            }
        }
    }

    public SolidColorBrush CustomPrimaryBrush =>
        new(PcRgbColor.FromHex(_override.CustomConfig.PrimaryColorHex, PcRgbColor.Cyan).ToMediaColor());

    public int CustomBrightness
    {
        get => _override.CustomConfig.Brightness;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (_override.CustomConfig.Brightness != clamped)
            {
                _override.CustomConfig.Brightness = clamped;
                OnPropertyChanged();
                _studio.NotifyConfigChanged();
            }
        }
    }

    public int CustomSpeed
    {
        get => _override.CustomConfig.Speed;
        set
        {
            int clamped = Math.Clamp(value, 1, 100);
            if (_override.CustomConfig.Speed != clamped)
            {
                _override.CustomConfig.Speed = clamped;
                OnPropertyChanged();
                _studio.NotifyConfigChanged();
            }
        }
    }

    public int SelectedHardwareModeIndex
    {
        get => _selectedHardwareModeIndex;
        set => SetProperty(ref _selectedHardwareModeIndex, value);
    }

    private async Task ResizeZoneAsync(int zoneIndex, int newSize)
    {
        _onStatus(UiText.Format("Применяем размер ARGB-зоны ({0} LED) для «{1}»...", newSize, Name));
        bool ok = await _studio.ResizeZoneAsync(Id, zoneIndex, newSize);
        _onStatus(ok
            ? UiText.Format("Размер ARGB-зоны обновлён ({0} LED). Кулеры и ленты готовы к управлению!", newSize)
            : UiText.Format("Не удалось изменить размер зоны для «{0}».", Name));
    }

    private async Task ApplyHardwareModeAsync(bool saveToFlash)
    {
        if (_isBusy || !HasHardwareModes) return;
        _isBusy = true;
        ApplyHardwareModeCommand.RaiseCanExecuteChanged();
        SaveHardwareModeCommand.RaiseCanExecuteChanged();
        try
        {
            var color = PcRgbColor.FromHex(_override.CustomConfig.PrimaryColorHex, PcRgbColor.Cyan);
            bool ok = await _studio.ApplyHardwareModeAsync(
                Id,
                _selectedHardwareModeIndex,
                color,
                _override.CustomConfig.Brightness,
                _override.CustomConfig.Speed,
                saveToFlash);

            OnPropertyChanged(nameof(SyncWithMaster));
            OnPropertyChanged(nameof(IsIndependent));
            OnPropertyChanged(nameof(ModeSummaryPill));

            string modeName = Descriptor.HardwareModes.ElementAtOrDefault(_selectedHardwareModeIndex)?.Name ?? UiText.Get("Режим");
            _onStatus(ok
                ? (saveToFlash
                    ? UiText.Format("Аппаратный режим «{0}» сохранён в память устройства «{1}».", modeName, Name)
                    : UiText.Format("Аппаратный режим «{0}» применён к «{1}».", modeName, Name))
                : UiText.Format("Контроллер «{0}» не подтвердил переключение аппаратного режима.", Name));
        }
        finally
        {
            _isBusy = false;
            ApplyHardwareModeCommand.RaiseCanExecuteChanged();
            SaveHardwareModeCommand.RaiseCanExecuteChanged();
        }
    }
}

public sealed class PcRgbViewModel : ObservableObject, IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly PcRgbStudioService _studio;
    private readonly Dispatcher _dispatcher;

    private PcHardwareRgbAudit _audit;
    private bool _isBusy;
    private string _statusMessage = string.Empty;
    private bool _isStatusError;
    private string _newPresetName = string.Empty;
    private double _primaryHue;
    private double _primarySat;
    private double _secondaryHue;
    private double _secondarySat;
    private bool _suppressColorSync;
    private double _liveThermalCelsius;
    private int _previewFrameQueued;
    private PcRgbColor[]? _latestPreviewFrame;

    public ObservableCollection<RgbPreviewLedViewModel> PreviewLeds { get; } = new();
    public ObservableCollection<RgbEffectCardViewModel> Effects { get; } = new();
    public ObservableCollection<RgbSwatchViewModel> QuickSwatches { get; } = new();
    public ObservableCollection<RgbPresetCardViewModel> Presets { get; } = new();
    public ObservableCollection<RgbDeviceCardViewModel> Devices { get; } = new();

    public IReadOnlyList<ChoiceItem<int>> FpsChoices { get; } =
    [
        new(UiText.Get("20 FPS (экономный)"), 20),
        new(UiText.Get("30 FPS (рекомендуется)"), 30),
        new(UiText.Get("45 FPS (плавный)"), 45),
        new(UiText.Get("60 FPS (макс. плавность)"), 60)
    ];

    public RelayCommand RefreshDevicesCommand { get; }
    public RelayCommand BlackoutAllCommand { get; }
    public RelayCommand InstallAndStartOpenRgbCommand { get; }
    public RelayCommand StartOpenRgbAdminCommand { get; }
    public RelayCommand StartOpenRgbUserCommand { get; }
    public RelayCommand OpenOpenRgbWindowCommand { get; }
    public RelayCommand OpenDynamicLightingSettingsCommand { get; }
    public RelayCommand SelectEffectCommand { get; }
    public RelayCommand ApplyPresetCommand { get; }
    public RelayCommand SaveCustomPresetCommand { get; }
    public RelayCommand DeleteCustomPresetCommand { get; }
    public RelayCommand SelectPrimarySwatchCommand { get; }
    public RelayCommand SelectSecondarySwatchCommand { get; }
    public RelayCommand SwapColorsCommand { get; }

    public PcRgbViewModel(SettingsService settingsService, PcRgbStudioService studio, Dispatcher dispatcher)
    {
        _settingsService = settingsService;
        _studio = studio;
        _dispatcher = dispatcher;
        _audit = studio.LastAudit;

        // Pre-allocate 24 live preview LED brushes on UI thread (zero per-frame allocations!)
        for (int i = 0; i < PcRgbStudioService.PreviewLedCount; i++)
            PreviewLeds.Add(new RgbPreviewLedViewModel());

        foreach (var eff in PcRgbCatalog.Effects)
            Effects.Add(new RgbEffectCardViewModel(eff));

        foreach (var hex in PcRgbCatalog.QuickSwatches)
            QuickSwatches.Add(new RgbSwatchViewModel(hex));

        RefreshDevicesCommand = new RelayCommand(async () => await RefreshDevicesAsync(), () => !_isBusy);
        BlackoutAllCommand = new RelayCommand(ExecuteBlackoutAll);
        InstallAndStartOpenRgbCommand = new RelayCommand(async () => await InstallAndStartOpenRgbAsync(), () => !_isBusy);
        StartOpenRgbAdminCommand = new RelayCommand(async () => await StartOpenRgbAsync(runAsAdmin: true), () => !_isBusy);
        StartOpenRgbUserCommand = new RelayCommand(async () => await StartOpenRgbAsync(runAsAdmin: false), () => !_isBusy);
        OpenOpenRgbWindowCommand = new RelayCommand(() =>
        {
            if (!_studio.OpenOpenRgbWindow())
                SetStatus(UiText.Get("Не удалось открыть окно OpenRGB."), isError: true);
        });
        OpenDynamicLightingSettingsCommand = new RelayCommand(() => _studio.OpenWindowsDynamicLightingSettings());

        SelectEffectCommand = new RelayCommand(p =>
        {
            if (p is PcRgbEffectType eff)
                SelectedEffect = eff;
        });

        ApplyPresetCommand = new RelayCommand(p =>
        {
            if (p is RgbPresetCardViewModel card)
                ApplyPreset(card.Preset);
        });

        SaveCustomPresetCommand = new RelayCommand(SaveCustomPreset);
        DeleteCustomPresetCommand = new RelayCommand(p =>
        {
            if (p is RgbPresetCardViewModel card && card.IsCustom)
                DeleteCustomPreset(card.Preset.Id);
        });

        SelectPrimarySwatchCommand = new RelayCommand(p =>
        {
            if (p is string hex) PrimaryColorHex = hex;
        });
        SelectSecondarySwatchCommand = new RelayCommand(p =>
        {
            if (p is string hex) SecondaryColorHex = hex;
        });
        SwapColorsCommand = new RelayCommand(SwapColors);

        SyncHsvFromSettings();
        RebuildPresets();
        SyncEffectSelectionState();

        _studio.DevicesChanged += OnStudioDevicesChanged;
        _studio.AuditUpdated += OnStudioAuditUpdated;
        _studio.PreviewFrameRendered += OnStudioPreviewFrameRendered;
        _studio.TelemetryTemperatureUpdated += OnStudioThermalUpdated;

        // Render initial static preview frame immediately so the strip looks alive on first open
        RenderImmediatePreviewSnapshot();
    }

    private PcRgbSettings Settings => _settingsService.Current.PcRgb;

    // ==================== STATUS & ENGINE BADGES ====================

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
                RefreshDevicesCommand.RaiseCanExecuteChanged();
                InstallAndStartOpenRgbCommand.RaiseCanExecuteChanged();
                StartOpenRgbAdminCommand.RaiseCanExecuteChanged();
                StartOpenRgbUserCommand.RaiseCanExecuteChanged();
            }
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

    public bool IsOpenRgbConnected => _audit.OpenRgbServerConnected;
    public bool IsOpenRgbInstalled => _audit.OpenRgbInstalled;
    public bool IsOpenRgbMissing => !_audit.OpenRgbInstalled && !_audit.OpenRgbServerConnected;
    public bool ShowStartOpenRgbButton => _audit.OpenRgbInstalled && !_audit.OpenRgbServerConnected;

    public string OpenRgbBadgeText =>
        _audit.OpenRgbServerConnected
            ? (string.IsNullOrWhiteSpace(_audit.OpenRgbVersion) ? UiText.Get("OpenRGB подключён") : UiText.Format("OpenRGB подключён ({0})", _audit.OpenRgbVersion))
            : _audit.OpenRgbInstalled
                ? (string.IsNullOrWhiteSpace(_audit.OpenRgbVersion) ? UiText.Get("OpenRGB установлен") : UiText.Format("OpenRGB установлен ({0})", _audit.OpenRgbVersion))
                : UiText.Get("OpenRGB не установлен");

    public string DynamicLightingBadgeText =>
        _audit.WindowsDynamicLightingCount > 0
            ? UiText.Format("Win11 Lighting: {0} устр.", _audit.WindowsDynamicLightingCount)
            : (_audit.WindowsDynamicLightingEnabled ? UiText.Get("Win11 Lighting: вкл") : UiText.Get("Win11 Lighting: 0 устр."));

    public bool HasDetectedDevices => Devices.Count > 0;
    public bool HasNoDetectedDevices => Devices.Count == 0;
    public bool HasSidebarBadge => Devices.Count > 0 || (IsRgbEnabled && SelectedEffect != PcRgbEffectType.Off);
    public string SidebarBadgeText => Devices.Count > 0 ? $"{Devices.Count} RGB" : UiText.Get("ВКЛ");

    public string DevicesCountSummary => Devices.Count == 0
        ? UiText.Get("Управляемые RGB-контроллеры пока не подключены")
        : UiText.Format("Активных контроллеров: {0} · Всего светодиодов: {1}", Devices.Count, Devices.Sum(d => d.Descriptor.LedCount));

    // Hardware diagnostic summary
    public string MotherboardSummary => _audit.MotherboardSummary;
    public string GpuSummary => _audit.GpuSummary;
    public string RamSummary => _audit.RamSummary;
    public string UsbControllersSummary => _audit.DetectedUsbRgbControllers.Count > 0
        ? string.Join(", ", _audit.DetectedUsbRgbControllers)
        : UiText.Get("Внешние USB ARGB-контроллеры не обнаружены");

    // ==================== MASTER LIGHTING CONTROLS ====================

    public bool IsRgbEnabled
    {
        get => Settings.Enabled;
        set
        {
            if (Settings.Enabled != value)
            {
                Settings.Enabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSidebarBadge));
                OnPropertyChanged(nameof(SidebarBadgeText));
                _studio.NotifyConfigChanged();
                RenderImmediatePreviewSnapshot();
            }
        }
    }

    public PcRgbEffectType SelectedEffect
    {
        get => Settings.MasterConfig.Effect;
        set
        {
            if (Settings.MasterConfig.Effect != value)
            {
                Settings.MasterConfig.Effect = value;
                if (value != PcRgbEffectType.Off && Settings.MasterConfig.Brightness == 0)
                {
                    Settings.MasterConfig.Brightness = 90;
                    OnPropertyChanged(nameof(Brightness));
                }
                if (value != PcRgbEffectType.Off && !Settings.Enabled)
                {
                    Settings.Enabled = true;
                    OnPropertyChanged(nameof(IsRgbEnabled));
                }
                OnPropertyChanged();
                SyncEffectSelectionState();
                RaiseEffectCapabilitiesChanged();
                OnPropertyChanged(nameof(HasSidebarBadge));
                OnPropertyChanged(nameof(SidebarBadgeText));
                _studio.NotifyConfigChanged();
                RenderImmediatePreviewSnapshot();
            }
        }
    }

    public PcRgbEffectDescriptor SelectedEffectInfo => PcRgbCatalog.GetEffectDescriptor(SelectedEffect);
    public bool ShowPrimaryColorPicker => SelectedEffectInfo.UsesPrimaryColor;
    public bool ShowSecondaryColorPicker => SelectedEffectInfo.UsesSecondaryColor;
    public bool ShowSpeedSlider => SelectedEffectInfo.IsAnimated && SelectedEffect != PcRgbEffectType.ThermalCpu && SelectedEffect != PcRgbEffectType.ScreenAmbilight;
    public bool ShowDirectionToggle => SelectedEffectInfo.UsesDirection;
    public bool ShowThermalLiveHint => SelectedEffect == PcRgbEffectType.ThermalCpu;
    public string LiveThermalHintText => _liveThermalCelsius > 5
        ? UiText.Format("Текущий нагрев / нагрузка ПК: ~{0:F0} °C", _liveThermalCelsius)
        : UiText.Get("Автоматически отслеживает температуру / нагрузку процессора");

    public string PrimaryColorHex
    {
        get => Settings.MasterConfig.PrimaryColorHex;
        set
        {
            var c = PcRgbColor.FromHex(value, Settings.MasterConfig.PrimaryColor);
            string hex = c.ToHex();
            if (!string.Equals(Settings.MasterConfig.PrimaryColorHex, hex, StringComparison.OrdinalIgnoreCase))
            {
                Settings.MasterConfig.PrimaryColorHex = hex;
                SyncHsvFromSettings();
                OnPropertyChanged();
                OnPropertyChanged(nameof(PrimaryColorBrush));
                _studio.NotifyConfigChanged();
                RenderImmediatePreviewSnapshot();
            }
        }
    }

    public string SecondaryColorHex
    {
        get => Settings.MasterConfig.SecondaryColorHex;
        set
        {
            var c = PcRgbColor.FromHex(value, Settings.MasterConfig.SecondaryColor);
            string hex = c.ToHex();
            if (!string.Equals(Settings.MasterConfig.SecondaryColorHex, hex, StringComparison.OrdinalIgnoreCase))
            {
                Settings.MasterConfig.SecondaryColorHex = hex;
                SyncHsvFromSettings();
                OnPropertyChanged();
                OnPropertyChanged(nameof(SecondaryColorBrush));
                _studio.NotifyConfigChanged();
                RenderImmediatePreviewSnapshot();
            }
        }
    }

    public SolidColorBrush PrimaryColorBrush => new(Settings.MasterConfig.PrimaryColor.ToMediaColor());
    public SolidColorBrush SecondaryColorBrush => new(Settings.MasterConfig.SecondaryColor.ToMediaColor());

    public double PrimaryHue
    {
        get => _primaryHue;
        set
        {
            double clamped = Math.Clamp(value, 0, 360);
            if (SetProperty(ref _primaryHue, clamped) && !_suppressColorSync)
                ApplyPrimaryHsv();
        }
    }

    public double PrimarySaturation
    {
        get => _primarySat;
        set
        {
            double clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _primarySat, clamped) && !_suppressColorSync)
                ApplyPrimaryHsv();
        }
    }

    public double SecondaryHue
    {
        get => _secondaryHue;
        set
        {
            double clamped = Math.Clamp(value, 0, 360);
            if (SetProperty(ref _secondaryHue, clamped) && !_suppressColorSync)
                ApplySecondaryHsv();
        }
    }

    public double SecondarySaturation
    {
        get => _secondarySat;
        set
        {
            double clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _secondarySat, clamped) && !_suppressColorSync)
                ApplySecondaryHsv();
        }
    }

    public int Brightness
    {
        get => Settings.MasterConfig.Brightness;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (Settings.MasterConfig.Brightness != clamped)
            {
                Settings.MasterConfig.Brightness = clamped;
                OnPropertyChanged();
                _studio.NotifyConfigChanged();
                RenderImmediatePreviewSnapshot();
            }
        }
    }

    public int Speed
    {
        get => Settings.MasterConfig.Speed;
        set
        {
            int clamped = Math.Clamp(value, 1, 100);
            if (Settings.MasterConfig.Speed != clamped)
            {
                Settings.MasterConfig.Speed = clamped;
                OnPropertyChanged();
                _studio.NotifyConfigChanged();
            }
        }
    }

    public bool DirectionReversed
    {
        get => Settings.MasterConfig.DirectionReversed;
        set
        {
            if (Settings.MasterConfig.DirectionReversed != value)
            {
                Settings.MasterConfig.DirectionReversed = value;
                OnPropertyChanged();
                _studio.NotifyConfigChanged();
            }
        }
    }

    public int TargetFps
    {
        get => Settings.TargetFps;
        set
        {
            int clamped = Math.Clamp(value, 10, 60);
            if (Settings.TargetFps != clamped)
            {
                Settings.TargetFps = clamped;
                OnPropertyChanged();
                _studio.NotifyConfigChanged();
            }
        }
    }

    public bool RestoreOnStartup
    {
        get => Settings.RestoreOnStartup;
        set
        {
            if (Settings.RestoreOnStartup != value)
            {
                Settings.RestoreOnStartup = value;
                OnPropertyChanged();
                _studio.NotifyConfigChanged();
            }
        }
    }

    public bool AutoStartOpenRgbEngine
    {
        get => Settings.AutoStartOpenRgbEngine;
        set
        {
            if (Settings.AutoStartOpenRgbEngine != value)
            {
                Settings.AutoStartOpenRgbEngine = value;
                OnPropertyChanged();
                _studio.NotifyConfigChanged();
            }
        }
    }

    public string NewPresetName
    {
        get => _newPresetName;
        set => SetProperty(ref _newPresetName, value);
    }

    // ==================== LIFECYCLE & ACTIONS ====================

    public void SetTabActive(bool active)
    {
        _studio.SetUiPreviewActive(active);
        if (active)
            _ = RefreshDevicesAsync(silent: true);
    }

    public async Task RefreshDevicesAsync(bool silent = false)
    {
        if (_isBusy) return;
        if (!silent) IsBusy = true;
        try
        {
            if (!silent)
                SetStatus(UiText.Get("Сканируем OpenRGB, Windows 11 Dynamic Lighting и USB ARGB-контроллеры..."), isError: false);

            var devs = await _studio.RefreshDevicesAsync(autoConnectOpenRgb: true);
            if (!silent)
            {
                SetStatus(devs.Count > 0
                    ? UiText.Format("Сканирование завершено: найдено RGB-контроллеров: {0}.", devs.Count)
                    : UiText.Get("Сканирование завершено. Если у ПК есть подсветка платы, кулеров ARGB, ОЗУ или видеокарты — установите/запустите движок OpenRGB кнопкой выше."),
                    isError: false);
            }
        }
        catch (Exception ex)
        {
            if (!silent)
                SetStatus(UiText.Format("Ошибка сканирования RGB: {0}", ex.Message), isError: true);
        }
        finally
        {
            if (!silent) IsBusy = false;
        }
    }

    private async Task InstallAndStartOpenRgbAsync()
    {
        if (_isBusy) return;
        IsBusy = true;
        try
        {
            var progress = new Progress<string>(msg => SetStatus(msg, isError: false));
            var (ok, message) = await _studio.InstallAndStartOpenRgbAsync(runAsAdmin: true, progress: progress);
            SetStatus(message, isError: !ok);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task StartOpenRgbAsync(bool runAsAdmin)
    {
        if (_isBusy) return;
        IsBusy = true;
        try
        {
            var progress = new Progress<string>(msg => SetStatus(msg, isError: false));
            var (ok, message) = await _studio.StartOpenRgbAndConnectAsync(runAsAdmin, progress);
            SetStatus(message, isError: !ok);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ExecuteBlackoutAll()
    {
        _studio.BlackoutAll();
        OnPropertyChanged(nameof(SelectedEffect));
        OnPropertyChanged(nameof(Brightness));
        SyncEffectSelectionState();
        RaiseEffectCapabilitiesChanged();
        OnPropertyChanged(nameof(HasSidebarBadge));
        OnPropertyChanged(nameof(SidebarBadgeText));
        RenderImmediatePreviewSnapshot();
        SetStatus(UiText.Get("Ночной режим включён: вся подсветка ПК погашена."), isError: false);
    }

    private void ApplyPreset(PcRgbPreset preset)
    {
        Settings.Enabled = true;
        Settings.MasterConfig = preset.Config.Clone();
        Settings.MasterConfig.Normalize();

        SyncHsvFromSettings();
        OnPropertyChanged(nameof(IsRgbEnabled));
        OnPropertyChanged(nameof(SelectedEffect));
        OnPropertyChanged(nameof(PrimaryColorHex));
        OnPropertyChanged(nameof(SecondaryColorHex));
        OnPropertyChanged(nameof(PrimaryColorBrush));
        OnPropertyChanged(nameof(SecondaryColorBrush));
        OnPropertyChanged(nameof(Brightness));
        OnPropertyChanged(nameof(Speed));
        OnPropertyChanged(nameof(DirectionReversed));
        OnPropertyChanged(nameof(HasSidebarBadge));
        OnPropertyChanged(nameof(SidebarBadgeText));
        SyncEffectSelectionState();
        RaiseEffectCapabilitiesChanged();

        _studio.NotifyConfigChanged();
        RenderImmediatePreviewSnapshot();
        SetStatus(UiText.Format("Применена сцена «{0}».", preset.Name), isError: false);
    }

    private void SaveCustomPreset()
    {
        string name = string.IsNullOrWhiteSpace(_newPresetName)
            ? UiText.Format("Сцена {0}", Settings.CustomPresets.Count + 1)
            : _newPresetName.Trim();

        var preset = new PcRgbPreset
        {
            Id = "custom-" + Guid.NewGuid().ToString("N")[..8],
            Name = name,
            Badge = PcRgbCatalog.GetEffectDescriptor(Settings.MasterConfig.Effect).DisplayName,
            IsBuiltIn = false,
            Config = Settings.MasterConfig.Clone()
        };

        Settings.CustomPresets.Add(preset);
        _settingsService.Save();
        NewPresetName = string.Empty;
        RebuildPresets();
        SetStatus(UiText.Format("Сцена «{0}» сохранена!", name), isError: false);
    }

    private void DeleteCustomPreset(string presetId)
    {
        int removed = Settings.CustomPresets.RemoveAll(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            _settingsService.Save();
            RebuildPresets();
            SetStatus(UiText.Get("Пользовательский пресет удалён."), isError: false);
        }
    }

    private void SwapColors()
    {
        string a = Settings.MasterConfig.PrimaryColorHex;
        string b = Settings.MasterConfig.SecondaryColorHex;
        Settings.MasterConfig.PrimaryColorHex = b;
        Settings.MasterConfig.SecondaryColorHex = a;
        SyncHsvFromSettings();
        OnPropertyChanged(nameof(PrimaryColorHex));
        OnPropertyChanged(nameof(SecondaryColorHex));
        OnPropertyChanged(nameof(PrimaryColorBrush));
        OnPropertyChanged(nameof(SecondaryColorBrush));
        _studio.NotifyConfigChanged();
        RenderImmediatePreviewSnapshot();
    }

    private void SyncHsvFromSettings()
    {
        _suppressColorSync = true;
        try
        {
            Settings.MasterConfig.PrimaryColor.ToHsv(out double ph, out double ps, out _);
            _primaryHue = Math.Round(ph, 1);
            _primarySat = Math.Round(ps * 100.0, 1);

            Settings.MasterConfig.SecondaryColor.ToHsv(out double sh, out double ss, out _);
            _secondaryHue = Math.Round(sh, 1);
            _secondarySat = Math.Round(ss * 100.0, 1);

            OnPropertyChanged(nameof(PrimaryHue));
            OnPropertyChanged(nameof(PrimarySaturation));
            OnPropertyChanged(nameof(SecondaryHue));
            OnPropertyChanged(nameof(SecondarySaturation));
        }
        finally
        {
            _suppressColorSync = false;
        }
    }

    private void ApplyPrimaryHsv()
    {
        var c = PcRgbColor.FromHsv(_primaryHue, _primarySat / 100.0, 1.0);
        Settings.MasterConfig.PrimaryColorHex = c.ToHex();
        OnPropertyChanged(nameof(PrimaryColorHex));
        OnPropertyChanged(nameof(PrimaryColorBrush));
        _studio.NotifyConfigChanged();
        RenderImmediatePreviewSnapshot();
    }

    private void ApplySecondaryHsv()
    {
        var c = PcRgbColor.FromHsv(_secondaryHue, _secondarySat / 100.0, 1.0);
        Settings.MasterConfig.SecondaryColorHex = c.ToHex();
        OnPropertyChanged(nameof(SecondaryColorHex));
        OnPropertyChanged(nameof(SecondaryColorBrush));
        _studio.NotifyConfigChanged();
        RenderImmediatePreviewSnapshot();
    }

    private void RebuildPresets()
    {
        Presets.Clear();
        foreach (var p in PcRgbCatalog.BuiltInPresets)
            Presets.Add(new RgbPresetCardViewModel(p));
        foreach (var p in Settings.CustomPresets)
            Presets.Add(new RgbPresetCardViewModel(p));
    }

    private void SyncEffectSelectionState()
    {
        var active = SelectedEffect;
        foreach (var card in Effects)
            card.IsSelected = card.Effect == active;
    }

    private void RaiseEffectCapabilitiesChanged()
    {
        OnPropertyChanged(nameof(SelectedEffectInfo));
        OnPropertyChanged(nameof(ShowPrimaryColorPicker));
        OnPropertyChanged(nameof(ShowSecondaryColorPicker));
        OnPropertyChanged(nameof(ShowSpeedSlider));
        OnPropertyChanged(nameof(ShowDirectionToggle));
        OnPropertyChanged(nameof(ShowThermalLiveHint));
    }

    private void RenderImmediatePreviewSnapshot()
    {
        var buf = new PcRgbColor[PcRgbStudioService.PreviewLedCount];
        var cfg = Settings.Enabled
            ? Settings.MasterConfig
            : new PcRgbEffectConfig { Effect = PcRgbEffectType.Off, Brightness = 0 };
        var sample = new PcRgbTelemetrySample(0.65, 0.35, 50, cfg.PrimaryColor, cfg.PrimaryColor, cfg.SecondaryColor);
        PcRgbEffectsEngine.RenderFrame(cfg, 1.2, sample, buf);
        ApplyPreviewFrameOnUi(buf);
    }

    private void OnStudioDevicesChanged(object? sender, IReadOnlyList<PcRgbDeviceDescriptor> descriptors)
    {
        _dispatcher.BeginInvoke(() =>
        {
            Devices.Clear();
            foreach (var d in descriptors)
            {
                var ov = _studio.GetOrCreateOverride(d.Id);
                Devices.Add(new RgbDeviceCardViewModel(d, ov, _studio, msg => SetStatus(msg, isError: false)));
            }

            OnPropertyChanged(nameof(HasDetectedDevices));
            OnPropertyChanged(nameof(HasNoDetectedDevices));
            OnPropertyChanged(nameof(DevicesCountSummary));
            OnPropertyChanged(nameof(HasSidebarBadge));
            OnPropertyChanged(nameof(SidebarBadgeText));
        });
    }

    private void OnStudioAuditUpdated(object? sender, PcHardwareRgbAudit audit)
    {
        _dispatcher.BeginInvoke(() =>
        {
            _audit = audit;
            OnPropertyChanged(nameof(IsOpenRgbConnected));
            OnPropertyChanged(nameof(IsOpenRgbInstalled));
            OnPropertyChanged(nameof(IsOpenRgbMissing));
            OnPropertyChanged(nameof(ShowStartOpenRgbButton));
            OnPropertyChanged(nameof(OpenRgbBadgeText));
            OnPropertyChanged(nameof(DynamicLightingBadgeText));
            OnPropertyChanged(nameof(MotherboardSummary));
            OnPropertyChanged(nameof(GpuSummary));
            OnPropertyChanged(nameof(RamSummary));
            OnPropertyChanged(nameof(UsbControllersSummary));
        });
    }

    private void OnStudioPreviewFrameRendered(object? sender, PcRgbColor[] frame)
    {
        _latestPreviewFrame = frame;
        if (Interlocked.Exchange(ref _previewFrameQueued, 1) != 0)
            return;

        _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            Interlocked.Exchange(ref _previewFrameQueued, 0);
            var latest = _latestPreviewFrame;
            if (latest is not null)
                ApplyPreviewFrameOnUi(latest);
        });
    }

    private void OnStudioThermalUpdated(object? sender, double celsius)
    {
        _dispatcher.BeginInvoke(() =>
        {
            _liveThermalCelsius = celsius;
            OnPropertyChanged(nameof(LiveThermalHintText));
        });
    }

    private void ApplyPreviewFrameOnUi(PcRgbColor[] colors)
    {
        int n = Math.Min(PreviewLeds.Count, colors.Length);
        for (int i = 0; i < n; i++)
        {
            PreviewLeds[i].Brush.Color = colors[i].ToMediaColor();
        }
    }

    private void SetStatus(string msg, bool isError)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => SetStatus(msg, isError));
            return;
        }
        IsStatusError = isError;
        StatusMessage = msg;
    }

    public void Dispose()
    {
        _studio.DevicesChanged -= OnStudioDevicesChanged;
        _studio.AuditUpdated -= OnStudioAuditUpdated;
        _studio.PreviewFrameRendered -= OnStudioPreviewFrameRendered;
        _studio.TelemetryTemperatureUpdated -= OnStudioThermalUpdated;
    }
}
