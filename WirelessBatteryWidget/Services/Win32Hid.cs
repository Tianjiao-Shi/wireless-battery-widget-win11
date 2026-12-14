using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WirelessBatteryWidget.Services;

internal sealed record HidInterfaceInfo(
    string DevicePath,
    ushort VendorId,
    ushort ProductId,
    ushort UsagePage,
    ushort Usage,
    ushort InputReportByteLength,
    ushort OutputReportByteLength,
    string ProductName);

/// <summary>
/// Shared read-safe Win32 HID enumeration and overlapped I/O helper.
/// Hard privacy boundary: never enumerates or opens standard input collections (UsagePage &lt; 0xFF00).
/// </summary>
internal static class Win32Hid
{
    public const ushort MinVendorUsagePage = 0xFF00;

    public static List<HidInterfaceInfo> EnumerateVendorInterfaces(List<string> diagnostics)
    {
        var result = new List<HidInterfaceInfo>();
        HidD_GetHidGuid(out var hidGuid);

        var devInfoSet = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devInfoSet == IntPtr.Zero || devInfoSet == new IntPtr(-1))
        {
            diagnostics.Add($"Win32Hid: SetupDiGetClassDevs failed (Win32={Marshal.GetLastWin32Error()})");
            return result;
        }

        try
        {
            uint index = 0;
            var ifaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };

            while (SetupDiEnumDeviceInterfaces(devInfoSet, IntPtr.Zero, ref hidGuid, index++, ref ifaceData))
            {
                SetupDiGetDeviceInterfaceDetail(devInfoSet, ref ifaceData, IntPtr.Zero, 0, out var requiredSize, IntPtr.Zero);
                if (requiredSize == 0) continue;

                var detailBuf = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATAW.cbSize is 8 on 64-bit, 6 on 32-bit.
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(devInfoSet, ref ifaceData, detailBuf, requiredSize, out _, IntPtr.Zero))
                    {
                        continue;
                    }

                    var devicePath = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
                    if (string.IsNullOrWhiteSpace(devicePath)) continue;

                    // Open with dwDesiredAccess = 0 (metadata query only; never touches input stream).
                    using var metaHandle = CreateFile(
                        devicePath,
                        0,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        0,
                        IntPtr.Zero);

                    if (metaHandle.IsInvalid) continue;

                    var attrs = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    if (!HidD_GetAttributes(metaHandle, ref attrs)) continue;

                    if (!HidD_GetPreparsedData(metaHandle, out var preparsed) || preparsed == IntPtr.Zero) continue;
                    try
                    {
                        if (HidP_GetCaps(preparsed, out var caps) != HIDP_STATUS_SUCCESS) continue;

                        // Hard privacy boundary: ignore all standard HID input collections (UsagePage < 0xFF00).
                        if (caps.UsagePage < MinVendorUsagePage) continue;

                        var productName = ReadProductString(metaHandle);
                        result.Add(new HidInterfaceInfo(
                            devicePath,
                            attrs.VendorID,
                            attrs.ProductID,
                            caps.UsagePage,
                            caps.Usage,
                            caps.InputReportByteLength,
                            caps.OutputReportByteLength,
                            productName));
                    }
                    finally
                    {
                        HidD_FreePreparsedData(preparsed);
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

        return result;
    }

    public static SafeFileHandle OpenOverlapped(string devicePath)
    {
        return CreateFile(
            devicePath,
            GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_OVERLAPPED,
            IntPtr.Zero);
    }

    public static bool WriteWithTimeout(
        SafeFileHandle handle,
        byte[] buffer,
        int timeoutMs,
        CancellationToken ct,
        out string error)
    {
        error = string.Empty;
        using var evt = new ManualResetEvent(false);
        var overlapped = new NativeOverlapped { EventHandle = evt.SafeWaitHandle.DangerousGetHandle() };

        var ok = WriteFile(handle, buffer, (uint)buffer.Length, out _, ref overlapped);
        if (!ok)
        {
            var err = Marshal.GetLastWin32Error();
            if (err != ERROR_IO_PENDING)
            {
                error = $"Win32={err}";
                return false;
            }

            var signaled = WaitHandle.WaitAny([evt, ct.WaitHandle], timeoutMs);
            if (signaled != 0)
            {
                CancelIoEx(handle, ref overlapped);
                error = signaled == 1 ? "Cancelled" : "Timeout";
                return false;
            }

            if (!GetOverlappedResult(handle, ref overlapped, out _, false))
            {
                error = $"OverlappedWin32={Marshal.GetLastWin32Error()}";
                return false;
            }
        }
        return true;
    }

    public static bool ReadWithTimeout(
        SafeFileHandle handle,
        byte[] buffer,
        int timeoutMs,
        CancellationToken ct,
        out int bytesRead,
        out string error)
    {
        bytesRead = 0;
        error = string.Empty;
        using var evt = new ManualResetEvent(false);
        var overlapped = new NativeOverlapped { EventHandle = evt.SafeWaitHandle.DangerousGetHandle() };

        var ok = ReadFile(handle, buffer, (uint)buffer.Length, out var immediateRead, ref overlapped);
        if (ok)
        {
            bytesRead = (int)immediateRead;
            return true;
        }

        var err = Marshal.GetLastWin32Error();
        if (err != ERROR_IO_PENDING)
        {
            error = $"Win32={err}";
            return false;
        }

        var signaled = WaitHandle.WaitAny([evt, ct.WaitHandle], timeoutMs);
        if (signaled != 0)
        {
            CancelIoEx(handle, ref overlapped);
            error = signaled == 1 ? "Cancelled" : "Timeout";
            return false;
        }

        if (!GetOverlappedResult(handle, ref overlapped, out var transferred, false))
        {
            error = $"OverlappedWin32={Marshal.GetLastWin32Error()}";
            return false;
        }

        bytesRead = (int)transferred;
        return true;
    }

    private static string ReadProductString(SafeFileHandle handle)
    {
        var sb = new StringBuilder(128);
        return HidD_GetProductString(handle, sb, (uint)(sb.Capacity * 2))
            ? sb.ToString().Trim()
            : string.Empty;
    }

    #region Win32 P/Invoke

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const int ERROR_IO_PENDING = 997;
    private const int HIDP_STATUS_SUCCESS = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll", SetLastError = true)]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool HidD_GetProductString(SafeFileHandle hidDeviceObject, StringBuilder buffer, uint bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(
        ref Guid classGuid,
        IntPtr enumerator,
        IntPtr hwndParent,
        uint flags);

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
        IntPtr deviceInfoData);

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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(
        SafeFileHandle hFile,
        byte[] lpBuffer,
        uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten,
        ref NativeOverlapped lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(
        SafeFileHandle hFile,
        byte[] lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        ref NativeOverlapped lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(
        SafeFileHandle hFile,
        ref NativeOverlapped lpOverlapped,
        out uint lpNumberOfBytesTransferred,
        bool bWait);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle hFile, ref NativeOverlapped lpOverlapped);

    #endregion
}
