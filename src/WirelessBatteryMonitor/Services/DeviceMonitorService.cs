using Microsoft.Win32;
using Windows.Devices.Radios;
using WirelessBatteryMonitor.Models;
using WirelessBatteryMonitor.Services.Providers;

namespace WirelessBatteryMonitor.Services;

public sealed class DeviceMonitorService : IDisposable
{
    private readonly List<IDeviceProvider> _providers;
    private readonly SettingsService _settingsService;
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly object _stateLock = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private Dictionary<string, WirelessDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
    private bool _hasCompletedInitialPoll;
    private bool _isBluetoothEnabled = true;
    private bool _isSuspended;
    private Radio? _bluetoothRadio;
    private long _pendingDebounceTrigger;
    private bool _disposed;

    public event EventHandler<IReadOnlyList<WirelessDevice>>? DevicesUpdated;
    public event EventHandler<WirelessDevice>? DeviceConnected;
    public event EventHandler<WirelessDevice>? DeviceDisconnected;
    public event EventHandler<bool>? BluetoothStateChanged;

    public bool IsBluetoothEnabled => _isBluetoothEnabled;

    public IReadOnlyList<WirelessDevice> CurrentDevices
    {
        get
        {
            lock (_stateLock)
            {
                return _devices.Values.Select(d => d.Clone()).ToList();
            }
        }
    }

    public DeviceMonitorService(SettingsService settingsService, IEnumerable<IDeviceProvider>? customProviders = null)
    {
        _settingsService = settingsService;
        _providers = customProviders?.ToList() ??
        [
            new PnpBluetoothProvider(),
            new GattBatteryProvider(),
            new HidControllerProvider(),
            new LogitechHidppProvider(),
            new RadioDongleBatteryProvider(),
            new GenericHidBatteryProvider(),
            new XboxGamepadProvider()
        ];

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    public void Start()
    {
        if (_disposed) return;

        _loopCts?.Cancel();
        _loopCts?.Dispose();
        _loopCts = new CancellationTokenSource();

        _ = InitializeBluetoothRadioMonitorAsync(_loopCts.Token);
        _loopTask = Task.Run(() => PollLoopAsync(_loopCts.Token));
    }

    public void TriggerImmediateRefresh(int debounceMs = 250)
    {
        if (_disposed || _isSuspended)
            return;

        if (!_settingsService.Current.AutoDiscoverDevices && _hasCompletedInitialPoll)
            return;

        long ticket = Interlocked.Increment(ref _pendingDebounceTrigger);
        _ = Task.Run(async () =>
        {
            try
            {
                if (debounceMs > 0)
                    await Task.Delay(debounceMs);

                if (Volatile.Read(ref _pendingDebounceTrigger) != ticket || _disposed || _isSuspended)
                    return;

                await RefreshNowAsync(_loopCts?.Token ?? CancellationToken.None);
            }
            catch
            {
                // Ignore cancellation during shutdown.
            }
        });
    }

    public async Task RefreshNowAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return;
        if (!await _pollGate.WaitAsync(0, cancellationToken))
            return;

        try
        {
            var allReadings = new List<DeviceReading>();

            // Poll all hardware providers in parallel with individual fault isolation
            var tasks = _providers.Select(async provider =>
            {
                try
                {
                    using var providerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    providerCts.CancelAfter(TimeSpan.FromSeconds(8));
                    return await provider.PollAsync(providerCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    LogService.Warn($"Provider '{provider.Name}' timed out during poll.");
                    return (IReadOnlyList<DeviceReading>)Array.Empty<DeviceReading>();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LogService.Warn($"Provider '{provider.Name}' error: {ex.Message}");
                    return (IReadOnlyList<DeviceReading>)Array.Empty<DeviceReading>();
                }
            }).ToArray();

            var providerResults = await Task.WhenAll(tasks);
            foreach (var list in providerResults)
            {
                allReadings.AddRange(list);
            }

            List<WirelessDevice> connectedEvents = new();
            List<WirelessDevice> disconnectedEvents = new();
            List<WirelessDevice> snapshot;

            lock (_stateLock)
            {
                var merged = DeviceMerger.Merge(allReadings, _devices);
                var nextMap = new Dictionary<string, WirelessDevice>(StringComparer.OrdinalIgnoreCase);

                foreach (var dev in merged)
                {
                    nextMap[dev.Id] = dev;

                    if (_hasCompletedInitialPoll)
                    {
                        bool wasConnected = _devices.TryGetValue(dev.Id, out var prev) && prev.IsConnected;
                        if (!wasConnected && dev.IsConnected)
                        {
                            connectedEvents.Add(dev.Clone());
                        }
                        else if (wasConnected && !dev.IsConnected)
                        {
                            disconnectedEvents.Add(dev.Clone());
                        }
                    }
                }

                // Also detect devices that completely disappeared from enumeration while previously connected
                if (_hasCompletedInitialPoll)
                {
                    foreach (var prev in _devices.Values)
                    {
                        if (prev.IsConnected && !nextMap.ContainsKey(prev.Id))
                        {
                            var disconnectedCopy = prev.Clone();
                            disconnectedCopy.IsConnected = false;
                            disconnectedCopy.BatteryPercent = null;
                            disconnectedCopy.BatteryStatus = BatteryStatus.Unknown;
                            disconnectedCopy.LastUpdated = DateTimeOffset.Now;
                            disconnectedEvents.Add(disconnectedCopy);
                        }
                    }
                }

                _devices = nextMap;
                _hasCompletedInitialPoll = true;
                snapshot = merged.Select(d => d.Clone()).ToList();
            }

            foreach (var c in connectedEvents)
                DeviceConnected?.Invoke(this, c);

            foreach (var d in disconnectedEvents)
                DeviceDisconnected?.Invoke(this, d);

            DevicesUpdated?.Invoke(this, snapshot);
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }
        catch (Exception ex)
        {
            LogService.Error($"Unexpected error during device poll: {ex.Message}");
        }
        finally
        {
            _pollGate.Release();
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        // Initial immediate scan
        await RefreshNowAsync(ct);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                int interval = Math.Clamp(_settingsService.Current.PollingIntervalSeconds, 5, 300);
                await Task.Delay(TimeSpan.FromSeconds(interval), ct);

                if (_isSuspended)
                    continue;

                // Re-check Bluetooth radio handle in case USB BT dongle was unplugged and replugged
                if (_bluetoothRadio is null)
                {
                    await InitializeBluetoothRadioMonitorAsync(ct);
                }

                if (_settingsService.Current.AutoDiscoverDevices)
                {
                    await RefreshNowAsync(ct);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LogService.Warn($"Poll loop error: {ex.Message}");
            }
        }
    }

    private async Task InitializeBluetoothRadioMonitorAsync(CancellationToken ct)
    {
        try
        {
            var radios = await Radio.GetRadiosAsync().AsTask(ct);
            var btRadio = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);

            if (_bluetoothRadio is not null)
            {
                _bluetoothRadio.StateChanged -= OnBluetoothRadioStateChanged;
            }

            _bluetoothRadio = btRadio;
            bool enabled = btRadio is not null && btRadio.State == RadioState.On;
            UpdateBluetoothState(enabled);

            if (_bluetoothRadio is not null)
            {
                _bluetoothRadio.StateChanged += OnBluetoothRadioStateChanged;
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"Bluetooth radio monitor initialization warning: {ex.Message}");
        }
    }

    private void OnBluetoothRadioStateChanged(Radio sender, object args)
    {
        bool enabled = sender.State == RadioState.On;
        LogService.Info($"Bluetooth radio state changed: {sender.State}");
        UpdateBluetoothState(enabled);
        // Give Windows Bluetooth stack a moment to settle, then refresh cleanly
        TriggerImmediateRefresh(debounceMs: enabled ? 1800 : 500);
    }

    private void UpdateBluetoothState(bool enabled)
    {
        if (_isBluetoothEnabled == enabled)
            return;

        _isBluetoothEnabled = enabled;
        BluetoothStateChanged?.Invoke(this, enabled);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _isSuspended = true;
            LogService.Info("System entering suspend mode; pausing hardware polling.");
        }
        else if (e.Mode == PowerModes.Resume)
        {
            _isSuspended = false;
            LogService.Info("System resumed from sleep; re-initializing Bluetooth radio monitor and refreshing devices.");
            _bluetoothRadio = null; // Force re-bind after sleep
            Native.HidNative.InvalidateDeviceCache();
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(2500); // Allow USB & Bluetooth drivers to reconnect after wake
                    if (!_disposed)
                    {
                        await InitializeBluetoothRadioMonitorAsync(_loopCts?.Token ?? CancellationToken.None);
                        await RefreshNowAsync(_loopCts?.Token ?? CancellationToken.None);
                    }
                }
                catch
                {
                    // Ignore shutdown races
                }
            });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        SystemEvents.PowerModeChanged -= OnPowerModeChanged;

        if (_bluetoothRadio is not null)
        {
            _bluetoothRadio.StateChanged -= OnBluetoothRadioStateChanged;
            _bluetoothRadio = null;
        }

        _loopCts?.Cancel();
        _loopCts?.Dispose();

        foreach (var p in _providers)
        {
            try { p.Dispose(); } catch { }
        }

        _pollGate.Dispose();
    }
}
