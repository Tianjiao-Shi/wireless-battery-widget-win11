namespace WirelessBatteryWidget.Services;

public sealed class BatteryCoordinator
{
    private readonly IReadOnlyList<IDeviceBatteryProvider> _providers;

    public BatteryCoordinator(IEnumerable<IDeviceBatteryProvider>? providers = null)
    {
        _providers = providers?.ToList() ??
        [
            new Hid24GProvider(),
            new LogitechHidppProvider(),
            new BleGattProvider(),
            new WindowsBluetoothBatteryProvider()
        ];
    }

    public async Task<BatterySnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        var tasks = _providers.Select(async provider =>
        {
            try
            {
                return await provider.ReadAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                return new ProviderResult([], [$"{provider.Name}: {ex.Message}"]);
            }
        }).ToArray();

        var results = await Task.WhenAll(tasks);

        var allReadings = results.SelectMany(r => r.Readings).ToList();
        var diagnostics = results.SelectMany(r => r.Diagnostics).ToList();

        var keyboard = allReadings
            .Where(r => r.Kind == DeviceKind.Keyboard)
            .OrderByDescending(r => r.Priority)
            .FirstOrDefault();

        var mouse = allReadings
            .Where(r => r.Kind == DeviceKind.Mouse)
            .OrderByDescending(r => r.Priority)
            .FirstOrDefault();

        return new BatterySnapshot(keyboard, mouse, allReadings, diagnostics);
    }
}
