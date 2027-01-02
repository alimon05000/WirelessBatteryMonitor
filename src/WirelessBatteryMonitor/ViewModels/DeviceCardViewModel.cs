using WirelessBatteryMonitor.Localization;
using System.Windows.Media;
using WirelessBatteryMonitor.Models;
using Color = System.Windows.Media.Color;

namespace WirelessBatteryMonitor.ViewModels;

public sealed class DeviceCardViewModel : ObservableObject
{
    private static readonly SolidColorBrush GreenBrush = Freeze(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly SolidColorBrush YellowBrush = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush RedBrush = Freeze(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly SolidColorBrush UnknownBrush = Freeze(Color.FromRgb(0x8B, 0x94, 0xA3));
    private static readonly SolidColorBrush ConnectedDotBrush = Freeze(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly SolidColorBrush DisconnectedDotBrush = Freeze(Color.FromRgb(0x8B, 0x94, 0xA3));

    private string _name = string.Empty;
    private DeviceType _deviceType;
    private ConnectionType _connectionType;
    private int? _batteryPercent;
    private BatteryStatus _batteryStatus;
    private bool _isConnected;
    private string _sourceProvider = string.Empty;
    private DateTimeOffset _lastUpdated;
    private DateTimeOffset? _lastBatteryUpdated;
    private bool _showInTaskbar = true;

    public string Id { get; }

    public string Name
    {
        get => _name;
        private set
        {
            if (SetProperty(ref _name, value))
                OnPropertyChanged(nameof(ShortTaskbarName));
        }
    }

    public string ShortTaskbarName
    {
        get
        {
            var n = _name.Trim();
            if (n.Length <= 16) return n;

            // Trim cleanly on word boundary if possible (e.g. "G304 Lightspeed Wireless Gaming Mouse" -> "G304 Lightspeed")
            int lastSpace = n.LastIndexOf(' ', 16);
            if (lastSpace >= 5)
                return n[..lastSpace].TrimEnd();

            return n[..15].TrimEnd() + "…";
        }
    }

    public DeviceType DeviceType
    {
        get => _deviceType;
        private set
        {
            if (SetProperty(ref _deviceType, value))
            {
                OnPropertyChanged(nameof(DeviceTypeLabel));
                OnPropertyChanged(nameof(IconGlyph));
            }
        }
    }

    public string DeviceTypeLabel => _deviceType.ToRussianLabel();
    public string IconGlyph => _deviceType.ToFluentGlyph();

    public ConnectionType ConnectionType
    {
        get => _connectionType;
        private set
        {
            if (SetProperty(ref _connectionType, value))
                OnPropertyChanged(nameof(ConnectionLabel));
        }
    }

    public string ConnectionLabel => _connectionType.ToRussianLabel();

    public int? BatteryPercent
    {
        get => _batteryPercent;
        private set
        {
            if (SetProperty(ref _batteryPercent, value))
                NotifyBatteryVisuals();
        }
    }

    public BatteryStatus BatteryStatus
    {
        get => _batteryStatus;
        private set
        {
            if (SetProperty(ref _batteryStatus, value))
                NotifyBatteryVisuals();
        }
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(ConnectionStatusText));
                OnPropertyChanged(nameof(StatusDotBrush));
                OnPropertyChanged(nameof(CardOpacity));
                NotifyBatteryVisuals();
            }
        }
    }

    public string SourceProvider
    {
        get => _sourceProvider;
        private set => SetProperty(ref _sourceProvider, value);
    }

    public DateTimeOffset LastUpdated
    {
        get => _lastUpdated;
        private set
        {
            if (SetProperty(ref _lastUpdated, value))
                OnPropertyChanged(nameof(LastUpdatedText));
        }
    }

    public bool ShowInTaskbar
    {
        get => _showInTaskbar;
        set => SetProperty(ref _showInTaskbar, value);
    }

    public bool HasBatteryPercent => _batteryPercent.HasValue && _isConnected;
    public bool IsCharging => _isConnected && _batteryStatus == BatteryStatus.Charging;
    public double CardOpacity => _isConnected ? 1.0 : 0.62;

    public string BatteryDisplayText
    {
        get
        {
            if (!_isConnected)
                return UiText.Get("Отключено");

            if (_batteryStatus == BatteryStatus.WiredNoBattery)
                return UiText.Get("От кабеля");

            if (!_batteryPercent.HasValue)
                return UiText.Get("Заряд неизвестен");

            return $"{_batteryPercent.Value}%";
        }
    }

    public string CompactBatteryText
    {
        get
        {
            if (!_isConnected || !_batteryPercent.HasValue)
                return "—";
            return IsCharging ? $"{_batteryPercent.Value}%⚡" : $"{_batteryPercent.Value}%";
        }
    }

    public string BatterySubLabel
    {
        get
        {
            if (!_isConnected) return UiText.Get("Не в сети");
            if (_batteryStatus == BatteryStatus.Charging) return UiText.Get("Заряжается");
            if (_batteryStatus == BatteryStatus.Full) return UiText.Get("Полностью заряжено");
            if (_batteryStatus == BatteryStatus.WiredNoBattery) return UiText.Get("Питание по USB");
            if (!_batteryPercent.HasValue) return UiText.Get("API не передаёт заряд");
            return _batteryPercent.Value switch
            {
                >= 70 => UiText.Get("Отличный заряд"),
                >= 30 => UiText.Get("Средний заряд"),
                _ => UiText.Get("Требуется зарядка")
            };
        }
    }

    public double BatteryProgressValue => HasBatteryPercent ? Math.Clamp(_batteryPercent!.Value, 0, 100) : 0;

    /// <summary>
    /// Exact specification color mapping:
    /// 70–100% green, 30–69% yellow, 0–29% red, unknown/disconnected gray.
    /// </summary>
    public SolidColorBrush BatteryBrush
    {
        get
        {
            if (!_isConnected || !_batteryPercent.HasValue)
                return UnknownBrush;

            return _batteryPercent.Value switch
            {
                >= 70 => GreenBrush,
                >= 30 => YellowBrush,
                _ => RedBrush
            };
        }
    }

    public string ConnectionStatusText => _isConnected ? UiText.Get("Подключено") : UiText.Get("Отключено");
    public SolidColorBrush StatusDotBrush => _isConnected ? ConnectedDotBrush : DisconnectedDotBrush;

    public string LastUpdatedText
    {
        get
        {
            var reference = _lastBatteryUpdated ?? _lastUpdated;
            var elapsed = DateTimeOffset.Now - reference;
            if (elapsed.TotalSeconds < 10)
                return UiText.Get("Обновлено только что");
            if (elapsed.TotalSeconds < 60)
                return UiText.Format("Обновлено {0} сек. назад", (int)elapsed.TotalSeconds);
            if (elapsed.TotalMinutes < 60)
                return UiText.Format("Обновлено {0} мин. назад", (int)elapsed.TotalMinutes);
            return UiText.Format("Обновлено в {0:HH:mm}", reference);
        }
    }

    public DeviceCardViewModel(WirelessDevice device)
    {
        Id = device.Id;
        UpdateFrom(device);
    }

    public void UpdateFrom(WirelessDevice device)
    {
        Name = device.Name;
        DeviceType = device.DeviceType;
        ConnectionType = device.ConnectionType;
        BatteryPercent = device.BatteryPercent;
        BatteryStatus = device.BatteryStatus;
        IsConnected = device.IsConnected;
        SourceProvider = device.SourceProvider;
        _lastBatteryUpdated = device.LastBatteryUpdated;
        LastUpdated = device.LastUpdated;
    }

    public void RefreshRelativeTimestamp()
    {
        OnPropertyChanged(nameof(LastUpdatedText));
    }

    private void NotifyBatteryVisuals()
    {
        OnPropertyChanged(nameof(HasBatteryPercent));
        OnPropertyChanged(nameof(IsCharging));
        OnPropertyChanged(nameof(BatteryDisplayText));
        OnPropertyChanged(nameof(CompactBatteryText));
        OnPropertyChanged(nameof(BatterySubLabel));
        OnPropertyChanged(nameof(BatteryProgressValue));
        OnPropertyChanged(nameof(BatteryBrush));
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
