namespace WirelessBatteryMonitor.Services;

public interface IDeviceProvider : IDisposable
{
    string Name { get; }

    Task<IReadOnlyList<DeviceReading>> PollAsync(CancellationToken cancellationToken);
}
