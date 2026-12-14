using System.Runtime.InteropServices;
using System.Text;

namespace WirelessBatteryWidget.Services;

/// <summary>
/// Fallback Bluetooth battery provider reading Windows PnP DEVPKEY_Bluetooth_Battery.
/// Covers Classic Bluetooth (BT Classic) keyboards/mice and BLE peripherals whose battery
/// Windows already tracks in "Bluetooth &amp; devices".
/// </summary>
public sealed class WindowsBluetoothBatteryProvider : IDeviceBatteryProvider
{
    public string Name => "Windows BT PnP";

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
        var readings = new List<DeviceBatteryReading>();
        var diagnostics = new List<string>();

        foreach (var enumerator in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" })
        {
            if (ct.IsCancellationRequested) break;

            var deviceIds = GetDeviceIdsForEnumerator(enumerator);
            foreach (var instanceId in deviceIds)
            {
                if (ct.IsCancellationRequested) break;

                if (CM_Locate_DevNode(out var devInst, instanceId, CM_LOCATE_DEVNODE_NORMAL) != CR_SUCCESS)
                {
                    continue;
                }

                // Only report devices that Windows marks as currently connected.
                if (!TryGetBoolProperty(devInst, DEVPKEY_Device_IsConnected, out var isConnected) || !isConnected)
                {
                    continue;
                }

                if (!TryGetByteProperty(devInst, DEVPKEY_Bluetooth_Battery, out var percent) || percent > 100)
                {
                    continue;
                }

                var name = TryGetStringProperty(devInst, DEVPKEY_Device_FriendlyName)
                           ?? TryGetStringProperty(devInst, DEVPKEY_Device_DeviceDesc)
                           ?? string.Empty;

                var kind = ClassifyPnPDevice(devInst, name);
                if (kind is null) continue;

                var displayName = string.IsNullOrWhiteSpace(name)
                    ? (kind == DeviceKind.Keyboard ? "Bluetooth Keyboard" : "Bluetooth Mouse")
                    : name.Trim();

                readings.Add(new DeviceBatteryReading(
                    kind.Value,
                    displayName,
                    "BT",
                    percent,
                    IsCharging: false,
                    Priority: 40));
            }
        }

        return new ProviderResult(readings, diagnostics);
    }

    private static DeviceKind? ClassifyPnPDevice(uint devInst, string name)
    {
        // 1. Bluetooth Class of Device (CoD) — most accurate for Classic BT & dual-mode peripherals.
        // Major Device Class bits [12:8] == 0x05 (Peripheral). Minor bits [7:6]: 0x40 = Keyboard, 0x80 = Pointing/Mouse.
        if (TryGetUInt32Property(devInst, DEVPKEY_Bluetooth_ClassOfDevice, out var cod) && cod != 0)
        {
            var major = (cod >> 8) & 0x1F;
            if (major == 0x05)
            {
                var hasKeyboard = (cod & 0x40) != 0;
                var hasMouse = (cod & 0x80) != 0;
                if (hasKeyboard && !hasMouse) return DeviceKind.Keyboard;
                if (hasMouse && !hasKeyboard) return DeviceKind.Mouse;
            }
            else if (major is 0x04 or 0x02 or 0x07) // Audio/Video, Phone, Wearable -> definitely not KB/Mouse
            {
                return null;
            }
        }

        // 2. Windows DeviceContainer Category (reliable for modern BLE HID peripherals without Classic CoD)
        if (TryGetStringListProperty(devInst, DEVPKEY_DeviceContainer_Category, out var categories))
        {
            var hasKeyboard = categories.Any(c => c.Equals("Input.Keyboard", StringComparison.OrdinalIgnoreCase));
            var hasMouse = categories.Any(c => c.Equals("Input.Mouse", StringComparison.OrdinalIgnoreCase));
            var isExcluded = categories.Any(c =>
                c.StartsWith("Input.Gaming", StringComparison.OrdinalIgnoreCase) ||
                c.StartsWith("Audio", StringComparison.OrdinalIgnoreCase) ||
                c.StartsWith("Wearable", StringComparison.OrdinalIgnoreCase));
            if (isExcluded) return null;
            if (hasKeyboard && !hasMouse) return DeviceKind.Keyboard;
            if (hasMouse && !hasKeyboard) return DeviceKind.Mouse;
        }

        // 3. Name heuristic (excluding audio/wearable/controller devices)
        var lower = name.ToLowerInvariant();
        if (NonPeripheralKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal)))
        {
            return null;
        }

        if (MouseKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal))) return DeviceKind.Mouse;
        if (KeyboardKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal))) return DeviceKind.Keyboard;

        return null;
    }

    private static List<string> GetDeviceIdsForEnumerator(string enumerator)
    {
        var result = new List<string>();
        if (CM_Get_Device_ID_List_Size(out var len, enumerator, CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT) != CR_SUCCESS || len <= 1)
        {
            return result;
        }

        var buffer = new char[len];
        if (CM_Get_Device_ID_List(enumerator, buffer, len, CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT) != CR_SUCCESS)
        {
            return result;
        }

        var start = 0;
        for (var i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] != '\0') continue;
            if (i == start) break; // double-null terminator
            result.Add(new string(buffer, start, i - start));
            start = i + 1;
        }

        return result;
    }

    private static bool TryGetByteProperty(uint devInst, DEVPROPKEY key, out byte value)
    {
        value = 0;
        uint size = 1;
        var buf = new byte[1];
        if (CM_Get_DevNode_Property(devInst, ref key, out var propType, buf, ref size, 0) != CR_SUCCESS)
        {
            return false;
        }
        if (propType != DEVPROP_TYPE_BYTE || size < 1) return false;
        value = buf[0];
        return true;
    }

    private static bool TryGetBoolProperty(uint devInst, DEVPROPKEY key, out bool value)
    {
        value = false;
        uint size = 1;
        var buf = new byte[1];
        if (CM_Get_DevNode_Property(devInst, ref key, out var propType, buf, ref size, 0) != CR_SUCCESS)
        {
            return false;
        }
        if (propType != DEVPROP_TYPE_BOOLEAN || size < 1) return false;
        value = buf[0] != 0;
        return true;
    }

    private static bool TryGetUInt32Property(uint devInst, DEVPROPKEY key, out uint value)
    {
        value = 0;
        uint size = 4;
        var buf = new byte[4];
        if (CM_Get_DevNode_Property(devInst, ref key, out var propType, buf, ref size, 0) != CR_SUCCESS)
        {
            return false;
        }
        if (propType != DEVPROP_TYPE_UINT32 || size < 4) return false;
        value = BitConverter.ToUInt32(buf, 0);
        return true;
    }

    private static string? TryGetStringProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        var cr = CM_Get_DevNode_Property(devInst, ref key, out _, null, ref size, 0);
        if (cr != CR_BUFFER_SMALL || size == 0) return null;

        var buf = new byte[size];
        if (CM_Get_DevNode_Property(devInst, ref key, out var propType, buf, ref size, 0) != CR_SUCCESS)
        {
            return null;
        }
        if (propType != DEVPROP_TYPE_STRING) return null;
        return Encoding.Unicode.GetString(buf).TrimEnd('\0');
    }

    private static bool TryGetStringListProperty(uint devInst, DEVPROPKEY key, out string[] values)
    {
        values = [];
        uint size = 0;
        var cr = CM_Get_DevNode_Property(devInst, ref key, out _, null, ref size, 0);
        if (cr != CR_BUFFER_SMALL || size == 0) return false;

        var buf = new byte[size];
        if (CM_Get_DevNode_Property(devInst, ref key, out var propType, buf, ref size, 0) != CR_SUCCESS)
        {
            return false;
        }
        if (propType != DEVPROP_TYPE_STRING_LIST && propType != DEVPROP_TYPE_STRING) return false;
        var raw = Encoding.Unicode.GetString(buf);
        values = raw.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return values.Length > 0;
    }

    #region CfgMgr32 Interop

    private const uint CR_SUCCESS = 0x00000000;
    private const uint CR_BUFFER_SMALL = 0x0000001A;
    private const uint CM_LOCATE_DEVNODE_NORMAL = 0x00000000;
    private const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x00000001;
    private const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;

    private const uint DEVPROP_TYPE_BYTE = 0x00000003;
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

    private static readonly DEVPROPKEY DEVPKEY_Bluetooth_Battery =
        new(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);

    private static readonly DEVPROPKEY DEVPKEY_Bluetooth_ClassOfDevice =
        new(new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"), 10);

    private static readonly DEVPROPKEY DEVPKEY_DeviceContainer_Category =
        new(new Guid("78C34FC8-104A-4ACA-9EA4-524D52996E57"), 90);

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;

        public DEVPROPKEY(Guid fmtid, uint pid)
        {
            this.fmtid = fmtid;
            this.pid = pid;
        }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_Size(out uint pulLen, string pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List(string pszFilter, [Out] char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNode(out uint pdnDevInst, string pDeviceID, uint ulFlags);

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
