using WirelessBatteryMonitor.Localization;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services;
using WirelessBatteryMonitor.Services.DeviceControl;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace WirelessBatteryMonitor.ViewModels;

/// <summary>
/// ViewModel driving the live 60 Hz Dual-Stick Calibration Radar, Circularity Tester,
/// Universal Windows DirectInput Calibrator (Wireless BT/2.4G &amp; Wired USB for PS/Xbox/8BitDo/Switch/Generic),
/// and optional Sony DualShock 4 / DualSense hardware RAM + NVS Flash calibration.
/// </summary>
public sealed class GamepadCalibrationViewModel : ObservableObject, IDisposable
{
    public const double RadarSizePx = 156.0;
    public const double RadarCenterPx = RadarSizePx / 2.0; // 78.0
    public const double RadarUnitRadiusPx = 60.0;          // 1.0 normalized unit -> 60 px
    private const double RawDotSize = 8.0;
    private const double CalDotSize = 12.0;

    private readonly Dispatcher _dispatcher;
    private readonly Action<GamepadCalibrationSettings> _saveCalibrationCallback;
    private readonly Action<string> _statusCallback;
    private readonly GamepadLiveReader _liveReader = new();
    private readonly CircularityTracker _leftCircularity = new();
    private readonly CircularityTracker _rightCircularity = new();

    private ConfigurableDevice? _device;
    private GamepadCalibrationSettings _calibration = new();
    private DirectInputAxisMap _lastAxisMap = DirectInputAxisMap.Generic;
    private GamepadAxesSnapshot? _latestSnapshot;

    private bool _isLivePollingAllowed;
    private bool _isSuppressingSave;
    private bool _isCalibratingCenter;
    private bool _isCalibratingRange;
    private bool _isRunningHardwareOp;
    private bool _isSonyHardwareRangeActive;

    // Center sampling accumulators
    private readonly List<(int Lx, int Ly, int Rx, int Ry)> _centerSamples = new();
    private const int CenterSampleTargetCount = 30;

    // Range sampling trackers
    private int _recMinLx, _recMaxLx, _recMinLy, _recMaxLy;
    private int _recMinRx, _recMaxRx, _recMinRy, _recMaxRy;

    // Live UI state
    private string _readerStatusText = UiText.Get("Выберите геймпад для запуска калибровки");
    private string _connectionBadgeText = UiText.Get("Готов");
    private string _calibrationBannerText = string.Empty;
    private bool _hasCalibrationBanner;
    private bool _hasLiveSignal;
    private bool _hasSystemCalibrationSaved;

    // Left stick visuals
    private double _leftRawDotLeft = RadarCenterPx - RawDotSize / 2.0;
    private double _leftRawDotTop = RadarCenterPx - RawDotSize / 2.0;
    private double _leftCalDotLeft = RadarCenterPx - CalDotSize / 2.0;
    private double _leftCalDotTop = RadarCenterPx - CalDotSize / 2.0;
    private PointCollection _leftCircularityPoints = new();
    private string _leftCoordsText = "X: +0.00   Y: +0.00";
    private string _leftRawText = UiText.Get("Сырой: —");
    private string _leftDriftBadgeText = "0.0%";
    private SolidColorBrush _leftDriftBrush = CreateFrozenBrush(0x10, 0xB9, 0x81);
    private string _leftCircularityText = UiText.Get("Округлость: —");

    // Right stick visuals
    private double _rightRawDotLeft = RadarCenterPx - RawDotSize / 2.0;
    private double _rightRawDotTop = RadarCenterPx - RawDotSize / 2.0;
    private double _rightCalDotLeft = RadarCenterPx - CalDotSize / 2.0;
    private double _rightCalDotTop = RadarCenterPx - CalDotSize / 2.0;
    private PointCollection _rightCircularityPoints = new();
    private string _rightCoordsText = "X: +0.00   Y: +0.00";
    private string _rightRawText = UiText.Get("Сырой: —");
    private string _rightDriftBadgeText = "0.0%";
    private SolidColorBrush _rightDriftBrush = CreateFrozenBrush(0x10, 0xB9, 0x81);
    private string _rightCircularityText = UiText.Get("Округлость: —");

    // Triggers
    private double _leftTriggerPercent;
    private double _rightTriggerPercent;

    // Deadzones
    private double _innerDeadzonePercent = 5.0;
    private double _outerDeadzonePercent;

    public RelayCommand CalibrateCenterCommand { get; }
    public RelayCommand ToggleRangeCalibrationCommand { get; }
    public RelayCommand ResetCircularityCommand { get; }
    public RelayCommand ResetCalibrationCommand { get; }
    public RelayCommand OpenJoyCplCommand { get; }

    // Sony DualShock 4 / DualSense Hardware On-Chip Calibration Commands
    public RelayCommand SonyHardwareCenterCommand { get; }
    public RelayCommand SonyHardwareRangeToggleCommand { get; }
    public RelayCommand SonyHardwareCommitFlashCommand { get; }

    public string ReaderStatusText
    {
        get => _readerStatusText;
        private set => SetProperty(ref _readerStatusText, value);
    }

    public string ConnectionBadgeText
    {
        get => _connectionBadgeText;
        private set => SetProperty(ref _connectionBadgeText, value);
    }

    public string CalibrationBannerText
    {
        get => _calibrationBannerText;
        private set
        {
            if (SetProperty(ref _calibrationBannerText, value))
                HasCalibrationBanner = !string.IsNullOrWhiteSpace(value);
        }
    }

    public bool HasCalibrationBanner
    {
        get => _hasCalibrationBanner;
        private set => SetProperty(ref _hasCalibrationBanner, value);
    }

    public bool HasLiveSignal
    {
        get => _hasLiveSignal;
        private set => SetProperty(ref _hasLiveSignal, value);
    }

    public bool HasSystemCalibrationSaved
    {
        get => _hasSystemCalibrationSaved;
        private set
        {
            if (SetProperty(ref _hasSystemCalibrationSaved, value))
                OnPropertyChanged(nameof(CalibrationStateSummary));
        }
    }

    public string CalibrationStateSummary
    {
        get
        {
            if (_calibration.LeftStick.IsCalibrated || _calibration.RightStick.IsCalibrated)
            {
                return _hasSystemCalibrationSaved
                    ? UiText.Get("Системная калибровка Windows + профиль активны")
                    : UiText.Get("Калибровка профиля активна");
            }
            return _hasSystemCalibrationSaved
                ? UiText.Get("Найдена сохранённая системная калибровка Windows")
                : UiText.Get("Заводские настройки (не калибровался)");
        }
    }

    public bool IsCalibratingCenter
    {
        get => _isCalibratingCenter;
        private set
        {
            if (SetProperty(ref _isCalibratingCenter, value))
                OnPropertyChanged(nameof(CenterButtonText));
        }
    }

    public string CenterButtonText => _isCalibratingCenter ? UiText.Get("Считывание центра...") : UiText.Get("1. Откалибровать центр");

    public bool IsCalibratingRange
    {
        get => _isCalibratingRange;
        private set
        {
            if (SetProperty(ref _isCalibratingRange, value))
                OnPropertyChanged(nameof(RangeButtonText));
        }
    }

    public string RangeButtonText => _isCalibratingRange ? UiText.Get("Завершить и применить") : UiText.Get("2. Калибровка радиуса 360°");

    // Sony PlayStation Hardware Section Visibility & State
    public bool ShowSonyHardwareSection => _device?.Capabilities.SupportsPlayStationHardwareCalibration ?? false;
    public bool IsSonyWireless => _device is not null && PlayStationHardwareCalibrator.IsWirelessPlayStation(_device);
    public bool CanRunSonyHardwareFlash => ShowSonyHardwareSection && !IsSonyWireless && !_isRunningHardwareOp;

    public bool IsSonyHardwareRangeActive
    {
        get => _isSonyHardwareRangeActive;
        private set
        {
            if (SetProperty(ref _isSonyHardwareRangeActive, value))
                OnPropertyChanged(nameof(SonyRangeButtonText));
        }
    }

    public string SonyRangeButtonText => _isSonyHardwareRangeActive ? UiText.Get("Завершить радиус (ОЗУ)") : UiText.Get("Радиус (ОЗУ)");

    // Deadzone Geometry for Radar Rings
    public double InnerDeadzonePercent
    {
        get => _innerDeadzonePercent;
        set
        {
            double clamped = Math.Round(Math.Clamp(value, 0.0, 30.0), 0);
            if (SetProperty(ref _innerDeadzonePercent, clamped))
            {
                _calibration.LeftStick.InnerDeadzonePercent = clamped;
                _calibration.RightStick.InnerDeadzonePercent = clamped;
                OnPropertyChanged(nameof(DeadzoneCircleDiameter));
                OnPropertyChanged(nameof(DeadzoneCircleOffset));
                OnPropertyChanged(nameof(InnerDeadzoneDisplay));
                RefreshDotsFromLatestSample();
                if (!_isSuppressingSave) _saveCalibrationCallback(_calibration.Clone());
            }
        }
    }

    public string InnerDeadzoneDisplay => $"{_innerDeadzonePercent:0}%";
    public double DeadzoneCircleDiameter => Math.Max(0, (_innerDeadzonePercent / 100.0) * RadarUnitRadiusPx * 2.0);
    public double DeadzoneCircleOffset => RadarCenterPx - DeadzoneCircleDiameter / 2.0;

    public double OuterDeadzonePercent
    {
        get => _outerDeadzonePercent;
        set
        {
            double clamped = Math.Round(Math.Clamp(value, 0.0, 15.0), 0);
            if (SetProperty(ref _outerDeadzonePercent, clamped))
            {
                _calibration.LeftStick.OuterDeadzonePercent = clamped;
                _calibration.RightStick.OuterDeadzonePercent = clamped;
                OnPropertyChanged(nameof(OuterDeadzoneDisplay));
                RefreshDotsFromLatestSample();
                if (!_isSuppressingSave) _saveCalibrationCallback(_calibration.Clone());
            }
        }
    }

    public string OuterDeadzoneDisplay => $"{_outerDeadzonePercent:0}%";

    // Left Stick Radar Properties
    public double LeftRawDotLeft { get => _leftRawDotLeft; private set => SetProperty(ref _leftRawDotLeft, value); }
    public double LeftRawDotTop { get => _leftRawDotTop; private set => SetProperty(ref _leftRawDotTop, value); }
    public double LeftCalDotLeft { get => _leftCalDotLeft; private set => SetProperty(ref _leftCalDotLeft, value); }
    public double LeftCalDotTop { get => _leftCalDotTop; private set => SetProperty(ref _leftCalDotTop, value); }
    public PointCollection LeftCircularityPoints { get => _leftCircularityPoints; private set => SetProperty(ref _leftCircularityPoints, value); }
    public string LeftCoordsText { get => _leftCoordsText; private set => SetProperty(ref _leftCoordsText, value); }
    public string LeftRawText { get => _leftRawText; private set => SetProperty(ref _leftRawText, value); }
    public string LeftDriftBadgeText { get => _leftDriftBadgeText; private set => SetProperty(ref _leftDriftBadgeText, value); }
    public SolidColorBrush LeftDriftBrush { get => _leftDriftBrush; private set => SetProperty(ref _leftDriftBrush, value); }
    public string LeftCircularityText { get => _leftCircularityText; private set => SetProperty(ref _leftCircularityText, value); }

    // Right Stick Radar Properties
    public double RightRawDotLeft { get => _rightRawDotLeft; private set => SetProperty(ref _rightRawDotLeft, value); }
    public double RightRawDotTop { get => _rightRawDotTop; private set => SetProperty(ref _rightRawDotTop, value); }
    public double RightCalDotLeft { get => _rightCalDotLeft; private set => SetProperty(ref _rightCalDotLeft, value); }
    public double RightCalDotTop { get => _rightCalDotTop; private set => SetProperty(ref _rightCalDotTop, value); }
    public PointCollection RightCircularityPoints { get => _rightCircularityPoints; private set => SetProperty(ref _rightCircularityPoints, value); }
    public string RightCoordsText { get => _rightCoordsText; private set => SetProperty(ref _rightCoordsText, value); }
    public string RightRawText { get => _rightRawText; private set => SetProperty(ref _rightRawText, value); }
    public string RightDriftBadgeText { get => _rightDriftBadgeText; private set => SetProperty(ref _rightDriftBadgeText, value); }
    public SolidColorBrush RightDriftBrush { get => _rightDriftBrush; private set => SetProperty(ref _rightDriftBrush, value); }
    public string RightCircularityText { get => _rightCircularityText; private set => SetProperty(ref _rightCircularityText, value); }

    // Triggers
    public double LeftTriggerPercent { get => _leftTriggerPercent; private set => SetProperty(ref _leftTriggerPercent, value); }
    public double RightTriggerPercent { get => _rightTriggerPercent; private set => SetProperty(ref _rightTriggerPercent, value); }

    public GamepadCalibrationViewModel(
        Dispatcher dispatcher,
        Action<GamepadCalibrationSettings> saveCalibrationCallback,
        Action<string> statusCallback)
    {
        _dispatcher = dispatcher;
        _saveCalibrationCallback = saveCalibrationCallback;
        _statusCallback = statusCallback;

        _liveReader.SampleReceived += OnLiveSampleReceived;
        _liveReader.ReaderStateChanged += OnReaderStateChanged;

        CalibrateCenterCommand = new RelayCommand(ExecuteStartCenterCalibration);
        ToggleRangeCalibrationCommand = new RelayCommand(ExecuteToggleRangeCalibration);
        ResetCircularityCommand = new RelayCommand(ExecuteResetCircularity);
        ResetCalibrationCommand = new RelayCommand(ExecuteResetCalibration);
        OpenJoyCplCommand = new RelayCommand(() =>
        {
            if (!WindowsDirectInputCalibrator.OpenWindowsGameControllersPanel())
                _statusCallback(UiText.Get("Не удалось открыть системное окно joy.cpl"));
        });

        SonyHardwareCenterCommand = new RelayCommand(async () => await ExecuteSonyHardwareCenterAsync());
        SonyHardwareRangeToggleCommand = new RelayCommand(async () => await ExecuteSonyHardwareRangeToggleAsync());
        SonyHardwareCommitFlashCommand = new RelayCommand(async () => await ExecuteSonyHardwareCommitFlashAsync());
    }

    public GamepadCalibrationSettings ExportSettings() => _calibration.Clone();

    public void BindDevice(ConfigurableDevice? device, GamepadCalibrationSettings? savedCalibration)
    {
        _liveReader.Stop();
        _device = device;
        _latestSnapshot = null;
        _isCalibratingCenter = false;
        _isCalibratingRange = false;
        _isSonyHardwareRangeActive = false;
        _centerSamples.Clear();
        _leftCircularity.Reset();
        _rightCircularity.Reset();

        _isSuppressingSave = true;
        try
        {
            if (savedCalibration is not null)
            {
                _calibration = savedCalibration.Clone();
            }
            else
            {
                bool isXboxRange = device is not null && (device.XInputSlot.HasValue || device.VendorId == 0x045E);
                int max = isXboxRange ? 65535 : 255;
                _calibration = new GamepadCalibrationSettings
                {
                    AxisRangeMin = 0,
                    AxisRangeMax = max,
                    LeftStick = GamepadCalibrationSettings.CreateDefault(0, max),
                    RightStick = GamepadCalibrationSettings.CreateDefault(0, max)
                };
            }

            _lastAxisMap = DirectInputAxisMap.ForDevice(device?.VendorId, device?.ProductId);
            _innerDeadzonePercent = _calibration.LeftStick.InnerDeadzonePercent;
            _outerDeadzonePercent = _calibration.LeftStick.OuterDeadzonePercent;

            _hasSystemCalibrationSaved = device is { VendorId: not null, ProductId: not null } &&
                                         WindowsDirectInputCalibrator.HasSavedCalibration(device.VendorId.Value, device.ProductId.Value);

            ConnectionBadgeText = device is null
                ? UiText.Get("Не выбран")
                : device.ConnectionType == ConnectionType.WiredUsb
                    ? UiText.Get("USB • Проводной")
                    : UiText.Format("{0} • Беспроводной", device.ConnectionType.ToRussianLabel());

            ReaderStatusText = device is null
                ? UiText.Get("Выберите геймпад слева")
                : device.IsConnected
                    ? UiText.Get("Подключение к потоку стиков...")
                    : UiText.Get("Геймпад не в сети — включите контроллер для калибровки");

            CalibrationBannerText = string.Empty;
            HasLiveSignal = false;
            ResetVisualDotsToCenter();
        }
        finally
        {
            _isSuppressingSave = false;
        }

        NotifyAllMetadataProperties();
        UpdatePollingState();
    }

    public void SetLivePollingAllowed(bool allowed)
    {
        if (_isLivePollingAllowed == allowed)
            return;
        _isLivePollingAllowed = allowed;
        UpdatePollingState();
    }

    private void UpdatePollingState()
    {
        if (_isLivePollingAllowed && _device is { IsConnected: true, Capabilities.SupportsGamepadCalibration: true })
        {
            _liveReader.Start(_device);
        }
        else
        {
            _liveReader.Stop();
        }
    }

    /// <summary>
    /// Allows injecting live samples in unit tests or UI visual QA snapshots without hardware attached.
    /// </summary>
    public void InjectSampleForPreview(GamepadAxesSnapshot snapshot)
    {
        ProcessSnapshotOnUiThread(snapshot);
    }

    public void SeedCircularityPreview(double targetRadiusLeft = 0.99, double targetRadiusRight = 1.04)
    {
        _leftCircularity.Reset();
        _rightCircularity.Reset();
        for (int i = 0; i < CircularityTracker.SectorCount; i++)
        {
            double angle = (i + 0.5) * 2.0 * Math.PI / CircularityTracker.SectorCount;
            double jitterL = targetRadiusLeft + Math.Sin(angle * 4.0) * 0.03;
            double jitterR = targetRadiusRight + Math.Cos(angle * 4.0) * 0.055;
            _leftCircularity.RecordSample(Math.Cos(angle) * jitterL, Math.Sin(angle) * jitterL);
            _rightCircularity.RecordSample(Math.Cos(angle) * jitterR, Math.Sin(angle) * jitterR);
        }
        RebuildCircularityVisuals();
    }

    private void OnLiveSampleReceived(object? sender, GamepadAxesSnapshot snapshot)
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Render, () => ProcessSnapshotOnUiThread(snapshot));
    }

    private void OnReaderStateChanged(object? sender, string status)
    {
        _dispatcher.BeginInvoke(() => ReaderStatusText = status);
    }

    private void ProcessSnapshotOnUiThread(GamepadAxesSnapshot snap)
    {
        _latestSnapshot = snap;
        _lastAxisMap = snap.AxisMap;
        if (!HasLiveSignal)
        {
            HasLiveSignal = true;
            ReaderStatusText = UiText.Format("Сигнал активен • {0}", snap.SourceLabel);
            ConnectionBadgeText = snap.IsWireless ? UiText.Get("Беспроводной (Live)") : UiText.Get("Проводной USB (Live)");
        }

        // Sync axis min/max if device hasn't been calibrated yet
        if (!_calibration.LeftStick.IsCalibrated && !_calibration.RightStick.IsCalibrated &&
            (_calibration.AxisRangeMin != snap.AxisMin || _calibration.AxisRangeMax != snap.AxisMax))
        {
            _calibration.AxisRangeMin = snap.AxisMin;
            _calibration.AxisRangeMax = snap.AxisMax;
            var defL = GamepadCalibrationSettings.CreateDefault(snap.AxisMin, snap.AxisMax);
            defL.InnerDeadzonePercent = _innerDeadzonePercent;
            defL.OuterDeadzonePercent = _outerDeadzonePercent;
            var defR = defL.Clone();
            _calibration.LeftStick = defL;
            _calibration.RightStick = defR;
        }

        // Center Calibration Sampling
        if (_isCalibratingCenter)
        {
            _centerSamples.Add((snap.RawLeftX, snap.RawLeftY, snap.RawRightX, snap.RawRightY));
            CalibrationBannerText = UiText.Format("Отпустите оба стика... сбор данных ({0}/{1})", _centerSamples.Count, CenterSampleTargetCount);
            if (_centerSamples.Count >= CenterSampleTargetCount)
            {
                FinishCenterCalibration(snap);
            }
        }

        // Range Calibration Min/Max Recording
        if (_isCalibratingRange)
        {
            _recMinLx = Math.Min(_recMinLx, snap.RawLeftX);
            _recMaxLx = Math.Max(_recMaxLx, snap.RawLeftX);
            _recMinLy = Math.Min(_recMinLy, snap.RawLeftY);
            _recMaxLy = Math.Max(_recMaxLy, snap.RawLeftY);

            _recMinRx = Math.Min(_recMinRx, snap.RawRightX);
            _recMaxRx = Math.Max(_recMaxRx, snap.RawRightX);
            _recMinRy = Math.Min(_recMinRy, snap.RawRightY);
            _recMaxRy = Math.Max(_recMaxRy, snap.RawRightY);
        }

        UpdateStickDisplays(snap);
    }

    private void UpdateStickDisplays(GamepadAxesSnapshot snap)
    {
        double rawLx = StickCalibrationMath.NormalizeRaw(snap.RawLeftX, snap.AxisMin, snap.AxisMax);
        double rawLy = StickCalibrationMath.NormalizeRaw(snap.RawLeftY, snap.AxisMin, snap.AxisMax);
        double rawRx = StickCalibrationMath.NormalizeRaw(snap.RawRightX, snap.AxisMin, snap.AxisMax);
        double rawRy = StickCalibrationMath.NormalizeRaw(snap.RawRightY, snap.AxisMin, snap.AxisMax);

        var (calLx, calLy) = StickCalibrationMath.ApplyCalibration(
            snap.RawLeftX, snap.RawLeftY, _calibration.LeftStick, snap.AxisMin, snap.AxisMax);
        var (calRx, calRy) = StickCalibrationMath.ApplyCalibration(
            snap.RawRightX, snap.RawRightY, _calibration.RightStick, snap.AxisMin, snap.AxisMax);

        // Update circularity trackers from calibrated stick coordinates
        _leftCircularity.RecordSample(calLx, calLy);
        _rightCircularity.RecordSample(calRx, calRy);

        // Position dots on 156x156 canvas
        LeftRawDotLeft = RadarCenterPx + rawLx * RadarUnitRadiusPx - RawDotSize / 2.0;
        LeftRawDotTop = RadarCenterPx + rawLy * RadarUnitRadiusPx - RawDotSize / 2.0;
        LeftCalDotLeft = RadarCenterPx + calLx * RadarUnitRadiusPx - CalDotSize / 2.0;
        LeftCalDotTop = RadarCenterPx + calLy * RadarUnitRadiusPx - CalDotSize / 2.0;

        RightRawDotLeft = RadarCenterPx + rawRx * RadarUnitRadiusPx - RawDotSize / 2.0;
        RightRawDotTop = RadarCenterPx + rawRy * RadarUnitRadiusPx - RawDotSize / 2.0;
        RightCalDotLeft = RadarCenterPx + calRx * RadarUnitRadiusPx - CalDotSize / 2.0;
        RightCalDotTop = RadarCenterPx + calRy * RadarUnitRadiusPx - CalDotSize / 2.0;

        LeftCoordsText = FormatCoords(calLx, calLy);
        RightCoordsText = FormatCoords(calRx, calRy);
        LeftRawText = UiText.Format("Сырой: {0}, {1} • Центр: {2}, {3}", snap.RawLeftX, snap.RawLeftY, _calibration.LeftStick.CenterX, _calibration.LeftStick.CenterY);
        RightRawText = UiText.Format("Сырой: {0}, {1} • Центр: {2}, {3}", snap.RawRightX, snap.RawRightY, _calibration.RightStick.CenterX, _calibration.RightStick.CenterY);

        double leftDrift = StickCalibrationMath.ComputeRadialMagnitudePercent(calLx, calLy);
        double rightDrift = StickCalibrationMath.ComputeRadialMagnitudePercent(calRx, calRy);
        LeftDriftBadgeText = $"{leftDrift.ToString("0.0", CultureInfo.InvariantCulture)}%";
        RightDriftBadgeText = $"{rightDrift.ToString("0.0", CultureInfo.InvariantCulture)}%";
        LeftDriftBrush = PickDeviationBrush(leftDrift);
        RightDriftBrush = PickDeviationBrush(rightDrift);

        LeftTriggerPercent = Math.Round(snap.LeftTrigger * 100.0, 0);
        RightTriggerPercent = Math.Round(snap.RightTrigger * 100.0, 0);

        RebuildCircularityVisuals();
    }

    private void RebuildCircularityVisuals()
    {
        if (_leftCircularity.SampledSectors >= 3)
        {
            LeftCircularityPoints = ToPointCollection(_leftCircularity.BuildRadarPolygon(RadarCenterPx, RadarUnitRadiusPx));
            LeftCircularityText = UiText.Format("Округлость: ошибка {0}% ({1:0}%)", _leftCircularity.AverageErrorPercent.ToString("0.0", CultureInfo.InvariantCulture), _leftCircularity.CoveragePercent);
        }
        else
        {
            LeftCircularityPoints = new PointCollection();
            LeftCircularityText = UiText.Get("Покрутите стик по кругу для теста");
        }

        if (_rightCircularity.SampledSectors >= 3)
        {
            RightCircularityPoints = ToPointCollection(_rightCircularity.BuildRadarPolygon(RadarCenterPx, RadarUnitRadiusPx));
            RightCircularityText = UiText.Format("Округлость: ошибка {0}% ({1:0}%)", _rightCircularity.AverageErrorPercent.ToString("0.0", CultureInfo.InvariantCulture), _rightCircularity.CoveragePercent);
        }
        else
        {
            RightCircularityPoints = new PointCollection();
            RightCircularityText = UiText.Get("Покрутите стик по кругу для теста");
        }
    }

    private void RefreshDotsFromLatestSample()
    {
        if (_latestSnapshot.HasValue)
            UpdateStickDisplays(_latestSnapshot.Value);
    }

    private void ExecuteStartCenterCalibration()
    {
        if (!_latestSnapshot.HasValue)
        {
            CalibrationBannerText = UiText.Get("Нет сигнала от геймпада — нажмите кнопку на контроллере или слегка качните стик.");
            _statusCallback(CalibrationBannerText);
            return;
        }

        IsCalibratingRange = false;
        _centerSamples.Clear();
        IsCalibratingCenter = true;
        CalibrationBannerText = UiText.Get("Не трогайте стики — выполняется точный замер нейтральной точки...");
    }

    private void FinishCenterCalibration(GamepadAxesSnapshot snap)
    {
        IsCalibratingCenter = false;
        if (_centerSamples.Count == 0)
            return;

        int avgLx = (int)Math.Round(_centerSamples.Average(s => s.Lx), MidpointRounding.AwayFromZero);
        int avgLy = (int)Math.Round(_centerSamples.Average(s => s.Ly), MidpointRounding.AwayFromZero);
        int avgRx = (int)Math.Round(_centerSamples.Average(s => s.Rx), MidpointRounding.AwayFromZero);
        int avgRy = (int)Math.Round(_centerSamples.Average(s => s.Ry), MidpointRounding.AwayFromZero);

        _calibration.AxisRangeMin = snap.AxisMin;
        _calibration.AxisRangeMax = snap.AxisMax;

        _calibration.LeftStick.CenterX = avgLx;
        _calibration.LeftStick.CenterY = avgLy;
        if (!_calibration.LeftStick.IsCalibrated)
        {
            _calibration.LeftStick.MinX = snap.AxisMin;
            _calibration.LeftStick.MaxX = snap.AxisMax;
            _calibration.LeftStick.MinY = snap.AxisMin;
            _calibration.LeftStick.MaxY = snap.AxisMax;
        }
        _calibration.LeftStick.IsCalibrated = true;

        _calibration.RightStick.CenterX = avgRx;
        _calibration.RightStick.CenterY = avgRy;
        if (!_calibration.RightStick.IsCalibrated)
        {
            _calibration.RightStick.MinX = snap.AxisMin;
            _calibration.RightStick.MaxX = snap.AxisMax;
            _calibration.RightStick.MinY = snap.AxisMin;
            _calibration.RightStick.MaxY = snap.AxisMax;
        }
        _calibration.RightStick.IsCalibrated = true;

        _calibration.LastCalibratedUtc = DateTimeOffset.UtcNow;
        _calibration.LastCalibrationMode = snap.IsWireless ? UiText.Get("Беспроводная системная калибровка") : UiText.Get("USB системная калибровка");

        ApplyAndPersistUniversalCalibration(UiText.Get("Центр стиков откалиброван!"));
    }

    private void ExecuteToggleRangeCalibration()
    {
        if (!_latestSnapshot.HasValue)
        {
            CalibrationBannerText = UiText.Get("Нет сигнала от геймпада — нажмите кнопку на контроллере или слегка качните стик.");
            _statusCallback(CalibrationBannerText);
            return;
        }

        if (!IsCalibratingRange)
        {
            IsCalibratingCenter = false;
            var s = _latestSnapshot.Value;
            _recMinLx = _recMaxLx = s.RawLeftX;
            _recMinLy = _recMaxLy = s.RawLeftY;
            _recMinRx = _recMaxRx = s.RawRightX;
            _recMinRy = _recMaxRy = s.RawRightY;
            _leftCircularity.Reset();
            _rightCircularity.Reset();
            IsCalibratingRange = true;
            CalibrationBannerText = UiText.Get("Медленно покрутите оба стика по полному кругу 3–4 раза, затем нажмите «Завершить и применить».");
        }
        else
        {
            IsCalibratingRange = false;
            var s = _latestSnapshot.Value;
            int minSpan = Math.Max(20, (s.AxisMax - s.AxisMin) / 4);

            // Apply recorded bounds only on axes where the user actually rotated the stick!
            if (_recMaxLx - _recMinLx >= minSpan && _recMaxLy - _recMinLy >= minSpan)
            {
                _calibration.LeftStick.MinX = _recMinLx;
                _calibration.LeftStick.MaxX = _recMaxLx;
                _calibration.LeftStick.MinY = _recMinLy;
                _calibration.LeftStick.MaxY = _recMaxLy;
                _calibration.LeftStick.IsCalibrated = true;
            }

            if (_recMaxRx - _recMinRx >= minSpan && _recMaxRy - _recMinRy >= minSpan)
            {
                _calibration.RightStick.MinX = _recMinRx;
                _calibration.RightStick.MaxX = _recMaxRx;
                _calibration.RightStick.MinY = _recMinRy;
                _calibration.RightStick.MaxY = _recMaxRy;
                _calibration.RightStick.IsCalibrated = true;
            }

            _calibration.AxisRangeMin = s.AxisMin;
            _calibration.AxisRangeMax = s.AxisMax;
            _calibration.LastCalibratedUtc = DateTimeOffset.UtcNow;
            _calibration.LastCalibrationMode = s.IsWireless ? UiText.Get("Беспроводная системная (центр + радиус)") : UiText.Get("USB системная (центр + радиус)");

            ApplyAndPersistUniversalCalibration(UiText.Get("Диапазон хода 360° откалиброван!"));
        }
    }

    private void ApplyAndPersistUniversalCalibration(string prefix)
    {
        _saveCalibrationCallback(_calibration.Clone());

        if (_device is { VendorId: not null, ProductId: not null })
        {
            var (ok, msg) = WindowsDirectInputCalibrator.ApplySystemCalibration(
                _device.VendorId.Value,
                _device.ProductId.Value,
                _calibration,
                _lastAxisMap);

            HasSystemCalibrationSaved = ok || WindowsDirectInputCalibrator.HasSavedCalibration(_device.VendorId.Value, _device.ProductId.Value);
            CalibrationBannerText = $"{prefix} {msg}";
            _statusCallback(CalibrationBannerText);
        }
        else
        {
            CalibrationBannerText = UiText.Format("{0} Сохранено в активный профиль (используется текущая мёртвая зона).", prefix);
            _statusCallback(CalibrationBannerText);
        }

        OnPropertyChanged(nameof(CalibrationStateSummary));
    }

    private void ExecuteResetCircularity()
    {
        _leftCircularity.Reset();
        _rightCircularity.Reset();
        RebuildCircularityVisuals();
    }

    private void ExecuteResetCalibration()
    {
        IsCalibratingCenter = false;
        IsCalibratingRange = false;
        _leftCircularity.Reset();
        _rightCircularity.Reset();

        int min = _latestSnapshot?.AxisMin ?? _calibration.AxisRangeMin;
        int max = _latestSnapshot?.AxisMax ?? _calibration.AxisRangeMax;

        _calibration = new GamepadCalibrationSettings
        {
            AxisRangeMin = min,
            AxisRangeMax = max,
            LeftStick = GamepadCalibrationSettings.CreateDefault(min, max),
            RightStick = GamepadCalibrationSettings.CreateDefault(min, max)
        };

        _isSuppressingSave = true;
        InnerDeadzonePercent = 5.0;
        OuterDeadzonePercent = 0.0;
        _isSuppressingSave = false;

        _saveCalibrationCallback(_calibration.Clone());

        if (_device is { VendorId: not null, ProductId: not null })
        {
            var (_, msg) = WindowsDirectInputCalibrator.ResetSystemCalibration(_device.VendorId.Value, _device.ProductId.Value);
            HasSystemCalibrationSaved = false;
            CalibrationBannerText = msg;
            _statusCallback(msg);
        }
        else
        {
            HasSystemCalibrationSaved = false;
            CalibrationBannerText = UiText.Get("Калибровка профиля сброшена к заводским параметрам");
            _statusCallback(CalibrationBannerText);
        }

        OnPropertyChanged(nameof(CalibrationStateSummary));
        RefreshDotsFromLatestSample();
        RebuildCircularityVisuals();
    }

    // === Optional Sony PlayStation Hardware On-Chip Calibration (DualShock 4 / DualSense USB) ===

    private async Task ExecuteSonyHardwareCenterAsync()
    {
        if (_device is null || _isRunningHardwareOp) return;

        _isRunningHardwareOp = true;
        OnPropertyChanged(nameof(CanRunSonyHardwareFlash));
        CalibrationBannerText = UiText.Get("Отпустите стики — выполняется аппаратная калибровка центра контроллера Sony...");

        try
        {
            var (_, msg) = await PlayStationHardwareCalibrator.CalibrateCenterInHardwareRamAsync(_device);
            CalibrationBannerText = msg;
            _statusCallback(msg);
        }
        finally
        {
            _isRunningHardwareOp = false;
            OnPropertyChanged(nameof(CanRunSonyHardwareFlash));
        }
    }

    private async Task ExecuteSonyHardwareRangeToggleAsync()
    {
        if (_device is null || _isRunningHardwareOp) return;

        _isRunningHardwareOp = true;
        OnPropertyChanged(nameof(CanRunSonyHardwareFlash));

        try
        {
            if (!IsSonyHardwareRangeActive)
            {
                var (ok, msg) = await PlayStationHardwareCalibrator.BeginRangeCalibrationInHardwareRamAsync(_device);
                if (ok)
                {
                    IsSonyHardwareRangeActive = true;
                    _leftCircularity.Reset();
                    _rightCircularity.Reset();
                }
                CalibrationBannerText = msg;
                _statusCallback(msg);
            }
            else
            {
                var (ok, msg) = await PlayStationHardwareCalibrator.FinishRangeCalibrationInHardwareRamAsync(_device);
                if (ok) IsSonyHardwareRangeActive = false;
                CalibrationBannerText = msg;
                _statusCallback(msg);
            }
        }
        finally
        {
            _isRunningHardwareOp = false;
            OnPropertyChanged(nameof(CanRunSonyHardwareFlash));
        }
    }

    private async Task ExecuteSonyHardwareCommitFlashAsync()
    {
        if (_device is null || _isRunningHardwareOp) return;

        var confirm = System.Windows.MessageBox.Show(
            UiText.Get("Записать текущую аппаратную калибровку навсегда во внутреннюю Flash-память (NVS) контроллера?\n\n") +
            UiText.Get("Перед сохранением убедитесь на радаре выше, что оба стика точно стоят в центре и плавно доходят до краёв. Не отключайте USB-кабель во время записи."),
            UiText.Get("Запись во Flash-память контроллера Sony"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        _isRunningHardwareOp = true;
        OnPropertyChanged(nameof(CanRunSonyHardwareFlash));
        CalibrationBannerText = UiText.Get("Запись во Flash-память (NVS) — не отключайте USB-кабель...");

        try
        {
            var (_, msg) = await PlayStationHardwareCalibrator.CommitHardwareCalibrationToFlashAsync(_device);
            CalibrationBannerText = msg;
            _statusCallback(msg);
        }
        finally
        {
            _isRunningHardwareOp = false;
            OnPropertyChanged(nameof(CanRunSonyHardwareFlash));
        }
    }

    private void ResetVisualDotsToCenter()
    {
        LeftRawDotLeft = RightRawDotLeft = RadarCenterPx - RawDotSize / 2.0;
        LeftRawDotTop = RightRawDotTop = RadarCenterPx - RawDotSize / 2.0;
        LeftCalDotLeft = RightCalDotLeft = RadarCenterPx - CalDotSize / 2.0;
        LeftCalDotTop = RightCalDotTop = RadarCenterPx - CalDotSize / 2.0;
        LeftCircularityPoints = new PointCollection();
        RightCircularityPoints = new PointCollection();
        LeftCoordsText = RightCoordsText = "X: +0.00   Y: +0.00";
        LeftRawText = RightRawText = UiText.Get("Сырой: ожидание сигнала...");
        LeftDriftBadgeText = RightDriftBadgeText = "0.0%";
        LeftDriftBrush = RightDriftBrush = CreateFrozenBrush(0x10, 0xB9, 0x81);
        LeftCircularityText = RightCircularityText = UiText.Get("Покрутите стик по кругу для теста");
        LeftTriggerPercent = RightTriggerPercent = 0.0;
    }

    private void NotifyAllMetadataProperties()
    {
        OnPropertyChanged(nameof(ShowSonyHardwareSection));
        OnPropertyChanged(nameof(IsSonyWireless));
        OnPropertyChanged(nameof(CanRunSonyHardwareFlash));
        OnPropertyChanged(nameof(HasSystemCalibrationSaved));
        OnPropertyChanged(nameof(CalibrationStateSummary));
        OnPropertyChanged(nameof(InnerDeadzonePercent));
        OnPropertyChanged(nameof(InnerDeadzoneDisplay));
        OnPropertyChanged(nameof(DeadzoneCircleDiameter));
        OnPropertyChanged(nameof(DeadzoneCircleOffset));
        OnPropertyChanged(nameof(OuterDeadzonePercent));
        OnPropertyChanged(nameof(OuterDeadzoneDisplay));
        OnPropertyChanged(nameof(CenterButtonText));
        OnPropertyChanged(nameof(RangeButtonText));
        OnPropertyChanged(nameof(SonyRangeButtonText));
    }

    private static string FormatCoords(double x, double y)
    {
        string sx = x >= 0 ? $"+{x.ToString("0.00", CultureInfo.InvariantCulture)}" : x.ToString("0.00", CultureInfo.InvariantCulture);
        string sy = y >= 0 ? $"+{y.ToString("0.00", CultureInfo.InvariantCulture)}" : y.ToString("0.00", CultureInfo.InvariantCulture);
        return $"X: {sx}   Y: {sy}";
    }

    private static PointCollection ToPointCollection(List<(double X, double Y)> pts)
    {
        var col = new PointCollection(pts.Count);
        foreach (var (x, y) in pts)
            col.Add(new Point(x, y));
        col.Freeze();
        return col;
    }

    private static SolidColorBrush PickDeviationBrush(double percent)
    {
        if (percent <= 4.5) return CreateFrozenBrush(0x10, 0xB9, 0x81); // Emerald
        if (percent <= 14.0) return CreateFrozenBrush(0xF5, 0x9E, 0x0B); // Amber
        return CreateFrozenBrush(0x00, 0xA8, 0xFF);                      // Active Movement Cyan
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    public void Dispose()
    {
        _liveReader.SampleReceived -= OnLiveSampleReceived;
        _liveReader.ReaderStateChanged -= OnReaderStateChanged;
        _liveReader.Dispose();
    }
}
