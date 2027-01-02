using WirelessBatteryMonitor.Localization;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.ViewModels;

public sealed class DevicePreferenceViewModel : ObservableObject
{
    private readonly Action<string, bool, bool> _onChanged;
    private bool _showInMainWindow;
    private bool _showInTaskbar;
    private string _name;
    private DeviceType _deviceType;
    private bool _isConnected;

    public string DeviceId { get; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public DeviceType DeviceType
    {
        get => _deviceType;
        set
        {
            if (SetProperty(ref _deviceType, value))
            {
                OnPropertyChanged(nameof(IconGlyph));
                OnPropertyChanged(nameof(TypeLabel));
            }
        }
    }

    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            if (SetProperty(ref _isConnected, value))
                OnPropertyChanged(nameof(StatusLabel));
        }
    }

    public string IconGlyph => _deviceType.ToFluentGlyph();
    public string TypeLabel => _deviceType.ToRussianLabel();
    public string StatusLabel => _isConnected ? UiText.Get("Подключено") : UiText.Get("Не в сети");

    public bool ShowInMainWindow
    {
        get => _showInMainWindow;
        set
        {
            if (SetProperty(ref _showInMainWindow, value))
                _onChanged(DeviceId, _showInMainWindow, _showInTaskbar);
        }
    }

    public bool ShowInTaskbar
    {
        get => _showInTaskbar;
        set
        {
            if (SetProperty(ref _showInTaskbar, value))
                _onChanged(DeviceId, _showInMainWindow, _showInTaskbar);
        }
    }

    public DevicePreferenceViewModel(
        string deviceId,
        string name,
        DeviceType type,
        bool isConnected,
        bool showInMain,
        bool showInTaskbar,
        Action<string, bool, bool> onChanged)
    {
        DeviceId = deviceId;
        _name = name;
        _deviceType = type;
        _isConnected = isConnected;
        _showInMainWindow = showInMain;
        _showInTaskbar = showInTaskbar;
        _onChanged = onChanged;
    }
}
