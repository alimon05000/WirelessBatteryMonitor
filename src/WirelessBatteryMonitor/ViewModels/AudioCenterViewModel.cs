using WirelessBatteryMonitor.Localization;
using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WirelessBatteryMonitor.Services.Audio;

namespace WirelessBatteryMonitor.ViewModels;

public sealed class AudioEndpointItemViewModel : ObservableObject
{
    public string Id { get; }
    private string _name;
    private bool _isDefault;
    private string _iconGlyph;
    private int _volumePercent;
    private bool _isMuted;

    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public bool IsDefault { get => _isDefault; set => SetProperty(ref _isDefault, value); }
    public string IconGlyph { get => _iconGlyph; set => SetProperty(ref _iconGlyph, value); }
    public int VolumePercent { get => _volumePercent; set => SetProperty(ref _volumePercent, value); }
    public bool IsMuted { get => _isMuted; set => SetProperty(ref _isMuted, value); }

    public override string ToString() => Name;

    public AudioEndpointItemViewModel(AudioEndpointInfo info)
    {
        Id = info.Id;
        _name = info.Name;
        _isDefault = info.IsDefault;
        _iconGlyph = info.IconGlyph;
        _volumePercent = info.VolumePercent;
        _isMuted = info.IsMuted;
    }

    public void UpdateFrom(AudioEndpointInfo info)
    {
        Name = info.Name;
        IsDefault = info.IsDefault;
        IconGlyph = info.IconGlyph;
        VolumePercent = info.VolumePercent;
        IsMuted = info.IsMuted;
    }
}

public sealed class AudioAppSessionViewModel : ObservableObject
{
    private readonly AudioCenterService _audioService;
    private bool _suppressWrite;
    private string _displayName;
    private int _volumePercent;
    private bool _isMuted;
    private bool _isActive;
    private double _peakPercent;
    private BitmapSource? _appIcon;

    public string SessionKey { get; }
    public bool IsSystemSounds { get; }

    public string DisplayName { get => _displayName; private set => SetProperty(ref _displayName, value); }

    public BitmapSource? AppIcon
    {
        get => _appIcon;
        private set
        {
            if (SetProperty(ref _appIcon, value))
            {
                OnPropertyChanged(nameof(HasAppIcon));
                OnPropertyChanged(nameof(HasNoAppIcon));
            }
        }
    }

    public bool HasAppIcon => _appIcon is not null;
    public bool HasNoAppIcon => _appIcon is null;
    public string FallbackGlyph => IsSystemSounds ? "\uE7F5" : "\uE737";

    public int VolumePercent
    {
        get => _volumePercent;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _volumePercent, clamped))
            {
                OnPropertyChanged(nameof(VolumeText));
                if (!_suppressWrite)
                    _audioService.SetAppSessionVolume(SessionKey, clamped);
            }
        }
    }

    public string VolumeText => $"{_volumePercent}%";

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (SetProperty(ref _isMuted, value))
            {
                OnPropertyChanged(nameof(MuteGlyph));
                OnPropertyChanged(nameof(RowOpacity));
                if (!_suppressWrite)
                    _audioService.SetAppSessionMute(SessionKey, value);
            }
        }
    }

    public string MuteGlyph => _isMuted || _volumePercent == 0 ? "\uE74F" : "\uE767";
    public double RowOpacity => _isMuted ? 0.58 : 1.0;

    public bool IsActive { get => _isActive; private set => SetProperty(ref _isActive, value); }

    public double PeakPercent { get => _peakPercent; private set => SetProperty(ref _peakPercent, value); }

    public RelayCommand ToggleMuteCommand { get; }

    public AudioAppSessionViewModel(AudioAppSessionInfo info, AudioCenterService audioService)
    {
        _audioService = audioService;
        SessionKey = info.SessionKey;
        IsSystemSounds = info.IsSystemSounds;
        _displayName = info.DisplayName;
        _volumePercent = info.VolumePercent;
        _isMuted = info.IsMuted;
        _isActive = info.IsActive;
        _peakPercent = Math.Round(info.PeakLevel * 100.0, 1);
        _appIcon = audioService.GetAppIcon(info.ExecutablePath);

        ToggleMuteCommand = new RelayCommand(() => IsMuted = !IsMuted);
    }

    public void UpdateFrom(AudioAppSessionInfo info)
    {
        _suppressWrite = true;
        try
        {
            DisplayName = info.DisplayName;
            if (_appIcon is null && !string.IsNullOrWhiteSpace(info.ExecutablePath))
                AppIcon = _audioService.GetAppIcon(info.ExecutablePath);
            VolumePercent = info.VolumePercent;
            IsMuted = info.IsMuted;
            IsActive = info.IsActive;
            PeakPercent = Math.Round(info.PeakLevel * 100.0, 1);
        }
        finally
        {
            _suppressWrite = false;
        }
    }
}

/// <summary>
/// ViewModel powering the Windows 11 Audio Center (both MainWindow Audio tab, Tray Flyout Audio tab,
/// and the live Master Volume indicator pill in TaskbarStripWindow).
/// Uses a fast 120ms peak meter timer ONLY while the Audio UI is visible, and a light 1.5s sync otherwise.
/// </summary>
public sealed class AudioCenterViewModel : ObservableObject, IDisposable
{
    private readonly AudioCenterService _audioService;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _pollTimer;

    private bool _suppressWrite;
    private bool _isFastMeterActive;
    private int _refreshInFlight;
    private bool _disposed;

    private AudioEndpointItemViewModel? _selectedPlayback;
    private AudioEndpointItemViewModel? _selectedCapture;
    private int _masterVolume = 100;
    private bool _hasInitialVolumeSync;
    private bool _isMasterMuted;
    private double _masterPeakPercent;

    public event EventHandler<int>? MasterVolumeChanged;

    private int _micVolume = 100;
    private bool _isMicMuted;
    private double _micPeakPercent;

    public ObservableCollection<AudioEndpointItemViewModel> PlaybackDevices { get; } = new();
    public ObservableCollection<AudioEndpointItemViewModel> CaptureDevices { get; } = new();
    public ObservableCollection<AudioAppSessionViewModel> AppSessions { get; } = new();

    public RelayCommand ToggleMasterMuteCommand { get; }
    public RelayCommand ToggleMicMuteCommand { get; }
    public RelayCommand RefreshAudioCommand { get; }

    public AudioEndpointItemViewModel? SelectedPlayback
    {
        get => _selectedPlayback;
        set
        {
            if (SetProperty(ref _selectedPlayback, value) && value is not null && !_suppressWrite)
            {
                if (_audioService.SetDefaultEndpoint(value.Id))
                    RefreshNow();
            }
            OnPropertyChanged(nameof(HasPlaybackDevice));
            OnPropertyChanged(nameof(MasterOutputIconGlyph));
        }
    }

    public AudioEndpointItemViewModel? SelectedCapture
    {
        get => _selectedCapture;
        set
        {
            if (SetProperty(ref _selectedCapture, value) && value is not null && !_suppressWrite)
            {
                if (_audioService.SetDefaultEndpoint(value.Id))
                    RefreshNow();
            }
            OnPropertyChanged(nameof(HasCaptureDevice));
        }
    }

    public bool HasPlaybackDevice => _selectedPlayback is not null;
    public bool HasCaptureDevice => _selectedCapture is not null;
    public bool HasAppSessions => AppSessions.Count > 0;
    public bool HasNoAppSessions => AppSessions.Count == 0;

    public int MasterVolume
    {
        get => _masterVolume;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _masterVolume, clamped))
            {
                OnPropertyChanged(nameof(MasterVolumeText));
                OnPropertyChanged(nameof(MasterVolumeIconGlyph));
                if (!_suppressWrite && _selectedPlayback is not null)
                    _audioService.SetEndpointVolume(_selectedPlayback.Id, clamped);

                if (_hasInitialVolumeSync)
                    MasterVolumeChanged?.Invoke(this, clamped);
                else
                    _hasInitialVolumeSync = true;
            }
            else if (!_hasInitialVolumeSync)
            {
                _hasInitialVolumeSync = true;
            }
        }
    }

    public string MasterVolumeText => _isMasterMuted ? UiText.Get("Выкл") : $"{_masterVolume}%";

    public bool IsMasterMuted
    {
        get => _isMasterMuted;
        set
        {
            if (SetProperty(ref _isMasterMuted, value))
            {
                OnPropertyChanged(nameof(MasterVolumeText));
                OnPropertyChanged(nameof(MasterVolumeIconGlyph));
                if (!_suppressWrite && _selectedPlayback is not null)
                    _audioService.SetEndpointMute(_selectedPlayback.Id, value);
            }
        }
    }

    public string MasterVolumeIconGlyph => _isMasterMuted || _masterVolume == 0 ? "\uE74F"
        : _masterVolume < 34 ? "\uE993"
        : _masterVolume < 67 ? "\uE994"
        : "\uE767";

    public string MasterOutputIconGlyph => _selectedPlayback?.IconGlyph ?? "\uE7F5";

    public double MasterPeakPercent
    {
        get => _masterPeakPercent;
        private set => SetProperty(ref _masterPeakPercent, value);
    }

    public int MicVolume
    {
        get => _micVolume;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _micVolume, clamped))
            {
                OnPropertyChanged(nameof(MicVolumeText));
                if (!_suppressWrite && _selectedCapture is not null)
                    _audioService.SetEndpointVolume(_selectedCapture.Id, clamped);
            }
        }
    }

    public string MicVolumeText => _isMicMuted ? UiText.Get("Откл.") : $"{_micVolume}%";

    public bool IsMicMuted
    {
        get => _isMicMuted;
        set
        {
            if (SetProperty(ref _isMicMuted, value))
            {
                OnPropertyChanged(nameof(MicVolumeText));
                OnPropertyChanged(nameof(MicMuteGlyph));
                OnPropertyChanged(nameof(MicMuteButtonLabel));
                if (!_suppressWrite && _selectedCapture is not null)
                    _audioService.SetEndpointMute(_selectedCapture.Id, value);
            }
        }
    }

    public string MicMuteGlyph => _isMicMuted ? "\uEC54" : "\uE720";
    public string MicMuteButtonLabel => _isMicMuted ? UiText.Get("Микрофон выкл.") : UiText.Get("Микрофон вкл.");

    public double MicPeakPercent
    {
        get => _micPeakPercent;
        private set => SetProperty(ref _micPeakPercent, value);
    }

    public AudioCenterViewModel(AudioCenterService audioService, Dispatcher dispatcher)
    {
        _audioService = audioService;
        _dispatcher = dispatcher;

        ToggleMasterMuteCommand = new RelayCommand(() => IsMasterMuted = !IsMasterMuted);
        ToggleMicMuteCommand = new RelayCommand(() => IsMicMuted = !IsMicMuted);
        RefreshAudioCommand = new RelayCommand(RefreshNow);

        _pollTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(2500)
        };
        _pollTimer.Tick += (_, _) => QueueBackgroundRefresh(fullSnapshot: _isFastMeterActive);
        _pollTimer.Start();

        QueueBackgroundRefresh(fullSnapshot: true);
    }

    /// <summary>
    /// Boosts refresh cadence (220ms) when Audio tab or Flyout is open so live peak meters feel fluid,
    /// then drops back to ultra-light 2.5s master-volume-only sync on a background thread when closed (0% UI load).
    /// </summary>
    public void SetFastMeterMode(bool enabled)
    {
        if (_isFastMeterActive == enabled) return;
        _isFastMeterActive = enabled;
        _pollTimer.Interval = enabled ? TimeSpan.FromMilliseconds(220) : TimeSpan.FromMilliseconds(2500);
        if (enabled) QueueBackgroundRefresh(fullSnapshot: true);
    }

    public void AdjustMasterVolumeByWheel(int deltaPercent)
    {
        Task.Run(() =>
        {
            if (_audioService.AdjustDefaultPlaybackVolume(deltaPercent))
                QueueBackgroundRefresh(fullSnapshot: _isFastMeterActive);
        });
    }

    public void RefreshNow()
    {
        QueueBackgroundRefresh(fullSnapshot: true);
    }

    private void QueueBackgroundRefresh(bool fullSnapshot)
    {
        if (_disposed) return;
        if (Interlocked.CompareExchange(ref _refreshInFlight, 1, 0) != 0)
            return;

        Task.Run(() =>
        {
            try
            {
                if (_disposed) return;

                if (fullSnapshot)
                {
                    var snap = _audioService.CaptureSnapshot();
                    if (!_disposed)
                    {
                        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                        {
                            if (!_disposed) ApplySnapshot(snap);
                        });
                    }
                }
                else
                {
                    var light = _audioService.CaptureLightMasterSnapshot();
                    if (!_disposed &&
                        (light.MasterVolumePercent != _masterVolume ||
                         light.IsMasterMuted != _isMasterMuted ||
                         light.IsMicMuted != _isMicMuted))
                    {
                        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                        {
                            if (!_disposed) ApplyLightMasterSnapshot(light);
                        });
                    }
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _refreshInFlight, 0);
            }
        });
    }

    private void ApplyLightMasterSnapshot(AudioLightMasterSnapshot light)
    {
        _suppressWrite = true;
        try
        {
            if (light.HasPlaybackDevice)
            {
                MasterVolume = light.MasterVolumePercent;
                IsMasterMuted = light.IsMasterMuted;
            }
            if (light.HasCaptureDevice)
            {
                IsMicMuted = light.IsMicMuted;
            }
        }
        finally
        {
            _suppressWrite = false;
        }
    }

    private void ApplySnapshot(AudioCenterSnapshot snap)
    {
        _suppressWrite = true;
        try
        {
            SyncEndpoints(PlaybackDevices, snap.PlaybackDevices);
            SyncEndpoints(CaptureDevices, snap.CaptureDevices);

            var defOut = PlaybackDevices.FirstOrDefault(d => d.IsDefault) ?? PlaybackDevices.FirstOrDefault();
            if (!ReferenceEquals(_selectedPlayback, defOut))
            {
                _selectedPlayback = defOut;
                OnPropertyChanged(nameof(SelectedPlayback));
                OnPropertyChanged(nameof(HasPlaybackDevice));
                OnPropertyChanged(nameof(MasterOutputIconGlyph));
            }

            var outInfo = snap.PlaybackDevices.FirstOrDefault(d => d.IsDefault) ?? snap.PlaybackDevices.FirstOrDefault();
            if (outInfo is not null)
            {
                MasterVolume = outInfo.VolumePercent;
                IsMasterMuted = outInfo.IsMuted;
                MasterPeakPercent = outInfo.IsMuted ? 0 : Math.Round(outInfo.PeakLevel * 100.0, 1);
            }

            var defIn = CaptureDevices.FirstOrDefault(d => d.IsDefault) ?? CaptureDevices.FirstOrDefault();
            if (!ReferenceEquals(_selectedCapture, defIn))
            {
                _selectedCapture = defIn;
                OnPropertyChanged(nameof(SelectedCapture));
                OnPropertyChanged(nameof(HasCaptureDevice));
            }

            var inInfo = snap.CaptureDevices.FirstOrDefault(d => d.IsDefault) ?? snap.CaptureDevices.FirstOrDefault();
            if (inInfo is not null)
            {
                MicVolume = inInfo.VolumePercent;
                IsMicMuted = inInfo.IsMuted;
                MicPeakPercent = inInfo.IsMuted ? 0 : Math.Round(inInfo.PeakLevel * 100.0, 1);
            }

            SyncSessions(snap.AppSessions);
            OnPropertyChanged(nameof(HasAppSessions));
            OnPropertyChanged(nameof(HasNoAppSessions));
        }
        finally
        {
            _suppressWrite = false;
        }
    }

    private static void SyncEndpoints(ObservableCollection<AudioEndpointItemViewModel> target, List<AudioEndpointInfo> incoming)
    {
        var incomingById = incoming.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);

        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!incomingById.ContainsKey(target[i].Id))
                target.RemoveAt(i);
        }

        for (int i = 0; i < incoming.Count; i++)
        {
            var info = incoming[i];
            var existing = target.FirstOrDefault(x => string.Equals(x.Id, info.Id, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                target.Insert(Math.Min(i, target.Count), new AudioEndpointItemViewModel(info));
            }
            else
            {
                existing.UpdateFrom(info);
                int idx = target.IndexOf(existing);
                if (idx != i && i < target.Count)
                    target.Move(idx, i);
            }
        }
    }

    private void SyncSessions(List<AudioAppSessionInfo> incoming)
    {
        var incomingKeys = new HashSet<string>(incoming.Select(x => x.SessionKey), StringComparer.OrdinalIgnoreCase);

        for (int i = AppSessions.Count - 1; i >= 0; i--)
        {
            if (!incomingKeys.Contains(AppSessions[i].SessionKey))
                AppSessions.RemoveAt(i);
        }

        for (int i = 0; i < incoming.Count; i++)
        {
            var info = incoming[i];
            var existing = AppSessions.FirstOrDefault(x => string.Equals(x.SessionKey, info.SessionKey, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                AppSessions.Insert(Math.Min(i, AppSessions.Count), new AudioAppSessionViewModel(info, _audioService));
            }
            else
            {
                existing.UpdateFrom(info);
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _pollTimer.Stop();
    }
}
