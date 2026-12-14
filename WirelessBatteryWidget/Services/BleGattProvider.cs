using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WirelessBatteryWidget.Services;

/// <summary>
/// Universal BLE GATT Battery Service (0x180F / 0x2A19) provider using native Win32 BluetoothAPIs.dll.
/// Zero WinRT SDK projection dependency (~25MB saved in single-file publish).
/// </summary>
public sealed class BleGattProvider : IDeviceBatteryProvider
{
    public string Name => "BLE GATT";

    private static readonly Guid BatteryServiceGuid = new("0000180F-0000-1000-8000-00805F9B34FB");
    private const ushort BatteryLevelCharacteristicUuid = 0x2A19;
    private const uint BLUETOOTH_GATT_FLAG_NONE = 0x00000000;
    private const uint BLUETOOTH_GATT_FLAG_FORCE_READ_FROM_DEVICE = 0x00000004;

    private static readonly string[] KeyboardKeywords =
    [
        "keyboard", "kbd", "keychron", "nuphy", "hhkb", "filco", "leopold",
        "varmilo", "akko", "monsgeek", "wooting", "evo75", "kb1", "k380",
        "mx keys", "mx mechanical", "magic keyboard", "anne pro",
        "royal kludge", "r75", "rk61", "rk75", "rk84", "rk87", "rk96", "rk98", "rk100",
        "nj80", "键盘"
    ];

    private static readonly string[] MouseKeywords =
    [
        "mouse", "mx master", "mx anywhere", "mx vertical", "lift",
        "g pro", "superlight", "viper", "deathadder", "basilisk", "orochi",
        "magic mouse", "trackpad", "trackball", "x9", "鼠标"
    ];

    private static readonly string[] NonPeripheralKeywords =
    [
        "airpods", "buds", "headset", "headphone", "earbud", "speaker", "audio",
        "watch", "band", "controller", "gamepad", "xbox", "dualsense", "joy-con",
        "耳机", "音箱", "手表", "手环", "手柄"
    ];

    public Task<ProviderResult> ReadAsync(CancellationToken cancellationToken)
    {
        return Task.Run(() => ReadCore(cancellationToken), cancellationToken);
    }

    private static ProviderResult ReadCore(CancellationToken ct)
    {
        var diagnostics = new List<string>();
        var readings = new List<DeviceBatteryReading>();

        var guid = BatteryServiceGuid;
        var devInfoSet = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devInfoSet == IntPtr.Zero || devInfoSet == new IntPtr(-1))
        {
            return new ProviderResult(readings, diagnostics);
        }

        try
        {
            uint index = 0;
            var ifaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };

            while (!ct.IsCancellationRequested &&
                   SetupDiEnumDeviceInterfaces(devInfoSet, IntPtr.Zero, ref guid, index++, ref ifaceData))
            {
                var devInfoData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                SetupDiGetDeviceInterfaceDetail(devInfoSet, ref ifaceData, IntPtr.Zero, 0, out var requiredSize, ref devInfoData);
                if (requiredSize == 0) continue;

                var detailBuf = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(devInfoSet, ref ifaceData, detailBuf, requiredSize, out _, ref devInfoData))
                    {
                        continue;
                    }

                    var servicePath = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
                    if (string.IsNullOrWhiteSpace(servicePath)) continue;

                    // Walk up to parent BLE device node to verify connected state & classify KB/Mouse.
                    if (!TryInspectParentBleDevice(devInfoData.DevInst, out var isConnected, out var deviceName, out var kind))
                    {
                        continue;
                    }
                    if (!isConnected || kind is null) continue;

                    if (TryReadBatteryLevel(servicePath, out var percent))
                    {
                        readings.Add(new DeviceBatteryReading(
                            kind.Value,
                            deviceName,
                            "BLE",
                            percent,
                            IsCharging: false,
                            Priority: 50));
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfoSet);
        }

        return new ProviderResult(readings, diagnostics);
    }

    private static bool TryReadBatteryLevel(string servicePath, out int percent)
    {
        percent = 0;
        using var handle = CreateFile(
            servicePath,
            GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid) return false;

        // 1. Enumerate characteristics in this Battery Service (0x180F)
        ushort count = 0;
        var hr = BluetoothGATTGetCharacteristics(handle, IntPtr.Zero, 0, IntPtr.Zero, out count, BLUETOOTH_GATT_FLAG_NONE);
        if (count == 0 && hr != 0) return false;

        var charSize = Marshal.SizeOf<BTH_LE_GATT_CHARACTERISTIC>();
        var charsBuf = Marshal.AllocHGlobal(charSize * count);
        try
        {
            hr = BluetoothGATTGetCharacteristics(handle, IntPtr.Zero, count, charsBuf, out var actualCount, BLUETOOTH_GATT_FLAG_NONE);
            if (hr != 0 || actualCount == 0) return false;

            BTH_LE_GATT_CHARACTERISTIC? target = null;
            for (var i = 0; i < actualCount; i++)
            {
                var ch = Marshal.PtrToStructure<BTH_LE_GATT_CHARACTERISTIC>(IntPtr.Add(charsBuf, i * charSize));
                if (ch.CharacteristicUuid.IsShortUuid != 0 && ch.CharacteristicUuid.ShortUuid == BatteryLevelCharacteristicUuid)
                {
                    target = ch;
                    break;
                }
            }

            if (target is null) return false;
            var batteryChar = target.Value;

            // 2. Read Battery Level (0x2A19) — prefer uncached read, fall back to cached if radio rejects forced read.
            if (TryReadCharacteristicByte(handle, ref batteryChar, BLUETOOTH_GATT_FLAG_FORCE_READ_FROM_DEVICE, out var b) ||
                TryReadCharacteristicByte(handle, ref batteryChar, BLUETOOTH_GATT_FLAG_NONE, out b))
            {
                if (b <= 100)
                {
                    percent = b;
                    return true;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(charsBuf);
        }

        return false;
    }

    private static bool TryReadCharacteristicByte(
        SafeFileHandle handle,
        ref BTH_LE_GATT_CHARACTERISTIC characteristic,
        uint flags,
        out byte value)
    {
        value = 0;
        BluetoothGATTGetCharacteristicValue(handle, ref characteristic, 0, IntPtr.Zero, out var requiredBytes, flags);
        if (requiredBytes < 5) return false; // 4-byte DataSize + at least 1 byte Data

        var valBuf = Marshal.AllocHGlobal(requiredBytes);
        try
        {
            var hr = BluetoothGATTGetCharacteristicValue(handle, ref characteristic, requiredBytes, valBuf, out _, flags);
            if (hr != 0) return false;

            var dataSize = Marshal.ReadInt32(valBuf, 0);
            if (dataSize < 1) return false;

            value = Marshal.ReadByte(valBuf, 4);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(valBuf);
        }
    }

    private static bool TryInspectParentBleDevice(
        uint serviceDevInst,
        out bool isConnected,
        out string deviceName,
        out DeviceKind? kind)
    {
        isConnected = false;
        deviceName = string.Empty;
        kind = null;

        // Walk up to the owning BTHLE device node (stop once we hit a node with IsConnected
        // so we never climb past an offline device into "Microsoft 蓝牙 LE 枚举器").
        var current = serviceDevInst;
        for (var depth = 0; depth < 3; depth++)
        {
            if (CM_Get_Parent(out var parent, current, 0) != CR_SUCCESS) break;
            current = parent;

            var hasConnProp = TryGetBoolProperty(current, DEVPKEY_Device_IsConnected, out var conn);
            if (hasConnProp)
            {
                isConnected = conn;
                if (!isConnected) return false;
            }

            if (string.IsNullOrWhiteSpace(deviceName))
            {
                var name = TryGetStringProperty(current, DEVPKEY_Device_FriendlyName)
                           ?? TryGetStringProperty(current, DEVPKEY_Device_DeviceDesc);
                if (!string.IsNullOrWhiteSpace(name) && !name.Contains("Battery Service", StringComparison.OrdinalIgnoreCase))
                {
                    deviceName = name.Trim();
                }
            }

            if (kind is null && TryGetUInt32Property(current, DEVPKEY_Bluetooth_ClassOfDevice, out var cod) && cod != 0)
            {
                var major = (cod >> 8) & 0x1F;
                if (major == 0x05)
                {
                    var hasKb = (cod & 0x40) != 0;
                    var hasMs = (cod & 0x80) != 0;
                    if (hasKb && !hasMs) kind = DeviceKind.Keyboard;
                    else if (hasMs && !hasKb) kind = DeviceKind.Mouse;
                }
                else if (major is 0x04 or 0x02 or 0x07)
                {
                    return false;
                }
            }

            if (kind is null && TryGetStringListProperty(current, DEVPKEY_DeviceContainer_Category, out var categories))
            {
                var hasKb = categories.Any(c => c.Equals("Input.Keyboard", StringComparison.OrdinalIgnoreCase));
                var hasMs = categories.Any(c => c.Equals("Input.Mouse", StringComparison.OrdinalIgnoreCase));
                var isExcluded = categories.Any(c =>
                    c.StartsWith("Input.Gaming", StringComparison.OrdinalIgnoreCase) ||
                    c.StartsWith("Audio", StringComparison.OrdinalIgnoreCase) ||
                    c.StartsWith("Wearable", StringComparison.OrdinalIgnoreCase));
                if (isExcluded) return false;
                if (hasKb && !hasMs) kind = DeviceKind.Keyboard;
                else if (hasMs && !hasKb) kind = DeviceKind.Mouse;
            }

            // Once we've reached the owning BLE device node (has IsConnected), do not climb into the BT enumerator.
            if (hasConnProp) break;
        }

        if (kind is null && !string.IsNullOrWhiteSpace(deviceName))
        {
            var lower = deviceName.ToLowerInvariant();
            if (NonPeripheralKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal))) return false;
            if (MouseKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal))) kind = DeviceKind.Mouse;
            else if (KeyboardKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal))) kind = DeviceKind.Keyboard;
        }

        if (string.IsNullOrWhiteSpace(deviceName) && kind is not null)
        {
            deviceName = kind == DeviceKind.Keyboard ? "BLE Keyboard" : "BLE Mouse";
        }

        return kind is not null;
    }

    private static bool TryGetBoolProperty(uint devInst, DEVPROPKEY key, out bool value)
    {
        value = false;
        uint size = 1;
        var buf = new byte[1];
        if (CM_Get_DevNode_Property(devInst, ref key, out var propType, buf, ref size, 0) != CR_SUCCESS) return false;
        if (propType != DEVPROP_TYPE_BOOLEAN || size < 1) return false;
        value = buf[0] != 0;
        return true;
    }

    private static bool TryGetUInt32Property(uint devInst, DEVPROPKEY key, out uint value)
    {
        value = 0;
        uint size = 4;
        var buf = new byte[4];
        if (CM_Get_DevNode_Property(devInst, ref key, out var propType, buf, ref size, 0) != CR_SUCCESS) return false;
        if (propType != DEVPROP_TYPE_UINT32 || size < 4) return false;
        value = BitConverter.ToUInt32(buf, 0);
        return true;
    }

    private static string? TryGetStringProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        if (CM_Get_DevNode_Property(devInst, ref key, out _, null, ref size, 0) != CR_BUFFER_SMALL || size == 0) return null;
        var buf = new byte[size];
        if (CM_Get_DevNode_Property(devInst, ref key, out var propType, buf, ref size, 0) != CR_SUCCESS) return null;
        return propType == DEVPROP_TYPE_STRING ? Encoding.Unicode.GetString(buf).TrimEnd('\0') : null;
    }

    private static bool TryGetStringListProperty(uint devInst, DEVPROPKEY key, out string[] values)
    {
        values = [];
        uint size = 0;
        if (CM_Get_DevNode_Property(devInst, ref key, out _, null, ref size, 0) != CR_BUFFER_SMALL || size == 0) return false;
        var buf = new byte[size];
        if (CM_Get_DevNode_Property(devInst, ref key, out var propType, buf, ref size, 0) != CR_SUCCESS) return false;
        if (propType != DEVPROP_TYPE_STRING_LIST && propType != DEVPROP_TYPE_STRING) return false;
        var raw = Encoding.Unicode.GetString(buf);
        values = raw.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return values.Length > 0;
    }

    #region Win32 BluetoothGATT + SetupAPI + CfgMgr32 Interop

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    private const uint CR_SUCCESS = 0x00000000;
    private const uint CR_BUFFER_SMALL = 0x0000001A;
    private const uint DEVPROP_TYPE_UINT32 = 0x00000007;
    private const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
    private const uint DEVPROP_TYPE_STRING = 0x00000012;
    private const uint DEVPROP_TYPE_STRING_LIST = 0x00002012;

    private static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc =
        new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 2);

    private static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName =
        new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    private static readonly DEVPROPKEY DEVPKEY_Device_IsConnected =
        new(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 15);

    private static readonly DEVPROPKEY DEVPKEY_Bluetooth_ClassOfDevice =
        new(new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"), 10);

    private static readonly DEVPROPKEY DEVPKEY_DeviceContainer_Category =
        new(new Guid("78C34FC8-104A-4ACA-9EA4-524D52996E57"), 90);

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct BTH_LE_UUID
    {
        [FieldOffset(0)] public byte IsShortUuid;
        [FieldOffset(4)] public ushort ShortUuid;
        [FieldOffset(4)] public Guid LongUuid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BTH_LE_GATT_CHARACTERISTIC
    {
        public ushort ServiceHandle;
        public BTH_LE_UUID CharacteristicUuid;
        public ushort AttributeHandle;
        public ushort CharacteristicValueHandle;
        public byte IsBroadcastable;
        public byte IsReadable;
        public byte IsWritable;
        public byte IsWritableWithoutResponse;
        public byte IsSignedWritable;
        public byte IsNotifiable;
        public byte IsIndicatable;
        public byte HasExtendedProperties;
    }

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    private static extern int BluetoothGATTGetCharacteristics(
        SafeFileHandle hDevice,
        IntPtr service,
        ushort characteristicsBufferCount,
        IntPtr characteristicsBuffer,
        out ushort characteristicsBufferActual,
        uint flags);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    private static extern int BluetoothGATTGetCharacteristicValue(
        SafeFileHandle hDevice,
        ref BTH_LE_GATT_CHARACTERISTIC characteristic,
        uint characteristicValueDataSize,
        IntPtr characteristicValue,
        out ushort characteristicValueSizeRequired,
        uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_Property(
        uint dnDevInst,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        [Out] byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    #endregion
}
