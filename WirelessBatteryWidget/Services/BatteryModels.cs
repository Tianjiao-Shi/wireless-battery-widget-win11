namespace WirelessBatteryWidget.Services;

public enum DeviceKind
{
    Keyboard,
    Mouse
}

public sealed record DeviceBatteryReading(
    DeviceKind Kind,
    string DeviceName,
    string Transport,
    int Percent,
    bool IsCharging,
    int Priority);

public sealed record ProviderResult(
    IReadOnlyList<DeviceBatteryReading> Readings,
    IReadOnlyList<string> Diagnostics);

public sealed record BatterySnapshot(
    DeviceBatteryReading? Keyboard,
    DeviceBatteryReading? Mouse,
    IReadOnlyList<DeviceBatteryReading> AllReadings,
    IReadOnlyList<string> Diagnostics);

public interface IDeviceBatteryProvider
{
    string Name { get; }
    Task<ProviderResult> ReadAsync(CancellationToken cancellationToken);
}
