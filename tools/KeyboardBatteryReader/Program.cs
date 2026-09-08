using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

const ulong bluetoothAddress = 0xC38E0B6BA1C9;

var device = await BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress);
if (device is null)
{
    Console.Error.WriteLine("HXG KB1 could not be opened by Bluetooth address.");
    return 1;
}

using (device)
{
    var services = await device.GetGattServicesForUuidAsync(
        GattServiceUuids.Battery,
        BluetoothCacheMode.Uncached);
    if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
    {
        Console.Error.WriteLine($"Battery Service unavailable: {services.Status}");
        return 1;
    }

    using var service = services.Services[0];
    var characteristics = await service.GetCharacteristicsForUuidAsync(
        GattCharacteristicUuids.BatteryLevel,
        BluetoothCacheMode.Uncached);
    if (characteristics.Status != GattCommunicationStatus.Success || characteristics.Characteristics.Count == 0)
    {
        Console.Error.WriteLine($"Battery Level unavailable: {characteristics.Status}");
        return 1;
    }

    var value = await characteristics.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached);
    if (value.Status != GattCommunicationStatus.Success)
    {
        Console.Error.WriteLine($"Battery read failed: {value.Status}");
        return 1;
    }

    var reader = Windows.Storage.Streams.DataReader.FromBuffer(value.Value);
    Console.WriteLine($"HXG KB1 battery: {reader.ReadByte()}%");
}

return 0;
