using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WirelessBatteryWidget.Services;

/// <summary>
/// Universal Logitech HID++ 2.0 provider for Unifying, Logi Bolt, and Lightspeed 2.4G keyboards/mice.
/// Only opens Logitech vendor-defined HID++ collections (UsagePage 0xFF00 / 0xFF43); never touches input streams.
/// </summary>
public sealed class LogitechHidppProvider : IDeviceBatteryProvider
{
    public string Name => "Logitech HID++ 2.0";

    private const ushort LogitechVid = 0x046D;
    private const byte ReportIdShort = 0x10;
    private const byte ReportIdLong = 0x11;
    private const int ShortReportLen = 7;
    private const int LongReportLen = 20;
    private const byte SwId = 0x0A;
    private const int SlotTimeoutMs = 220;

    private const ushort FeatureDeviceTypeAndName = 0x0005;
    private const ushort FeatureBatteryStatus = 0x1000;
    private const ushort FeatureBatteryVoltage = 0x1001;
    private const ushort FeatureUnifiedBattery = 0x1004;

    public Task<ProviderResult> ReadAsync(CancellationToken cancellationToken)
    {
        return Task.Run(() => ReadCore(cancellationToken), cancellationToken);
    }

    private static ProviderResult ReadCore(CancellationToken ct)
    {
        var diagnostics = new List<string>();
        var readings = new List<DeviceBatteryReading>();

        var interfaces = Win32Hid.EnumerateVendorInterfaces(diagnostics)
            .Where(i => i.VendorId == LogitechVid &&
                        (i.UsagePage == 0xFF00 || i.UsagePage == 0xFF43) &&
                        (i.OutputReportByteLength == LongReportLen || i.OutputReportByteLength == ShortReportLen) &&
                        (i.InputReportByteLength == LongReportLen || i.InputReportByteLength == ShortReportLen))
            .OrderByDescending(i => i.OutputReportByteLength) // prefer 20-byte long reports
            .ToList();

        if (interfaces.Count == 0)
        {
            return new ProviderResult(readings, diagnostics);
        }

        // Deduplicate by physical device (VID+PID+ProductName) preferring long-report collection.
        var seenInterfaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var iface in interfaces)
        {
            if (ct.IsCancellationRequested) break;

            var ifaceKey = $"{iface.ProductId:X4}:{iface.UsagePage:X4}:{iface.ProductName}";
            if (!seenInterfaces.Add(ifaceKey)) continue;

            using var handle = Win32Hid.OpenOverlapped(iface.DevicePath);
            if (handle.IsInvalid) continue;

            var reportLen = iface.OutputReportByteLength >= LongReportLen ? LongReportLen : ShortReportLen;
            var reportId = reportLen == LongReportLen ? ReportIdLong : ReportIdShort;

            // Slots 1..6 = paired devices on Unifying/Bolt/Lightspeed receiver; 0xFF = direct wireless device.
            byte[] slots = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0xFF];
            foreach (var devIdx in slots)
            {
                if (ct.IsCancellationRequested) break;

                var reading = ProbeSlot(handle, reportId, reportLen, devIdx, iface.ProductName, ct);
                if (reading is null) continue;

                var devKey = $"{reading.Kind}:{reading.DeviceName}";
                if (seenDevices.Add(devKey))
                {
                    readings.Add(reading);
                }
            }
        }

        return new ProviderResult(readings, diagnostics);
    }

    private static DeviceBatteryReading? ProbeSlot(
        SafeFileHandle handle,
        byte reportId,
        int reportLen,
        byte devIdx,
        string fallbackProductName,
        CancellationToken ct)
    {
        // Step 1: Query IRoot (0x00) -> Feature 0x0005 (Device Type & Name)
        var typeNameIdx = GetFeatureIndex(handle, reportId, reportLen, devIdx, FeatureDeviceTypeAndName, ct);
        if (typeNameIdx is null or 0) return null;

        var kind = ReadDeviceKind(handle, reportId, reportLen, devIdx, typeNameIdx.Value, ct);
        if (kind is null) return null; // Skip receivers, headsets, presenters, etc.

        var name = ReadDeviceName(handle, reportId, reportLen, devIdx, typeNameIdx.Value, ct);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = string.IsNullOrWhiteSpace(fallbackProductName) ? "Logitech Device" : fallbackProductName;
        }

        // Step 2: Try battery features in order: 0x1004 (Unified) -> 0x1000 (Status) -> 0x1001 (Voltage)
        if (TryReadUnifiedBattery(handle, reportId, reportLen, devIdx, ct, out var pct, out var charging) ||
            TryReadBatteryStatus(handle, reportId, reportLen, devIdx, ct, out pct, out charging) ||
            TryReadBatteryVoltage(handle, reportId, reportLen, devIdx, ct, out pct, out charging))
        {
            return new DeviceBatteryReading(
                kind.Value,
                name,
                "2.4G HID++",
                Math.Clamp(pct, 0, 100),
                charging,
                Priority: 95);
        }

        return null;
    }

    private static byte? GetFeatureIndex(
        SafeFileHandle handle,
        byte reportId,
        int reportLen,
        byte devIdx,
        ushort featureId,
        CancellationToken ct)
    {
        var resp = SendRequest(
            handle, reportId, reportLen, devIdx,
            featureIndex: 0x00,
            functionId: 0x00,
            [(byte)(featureId >> 8), (byte)(featureId & 0xFF), 0x00],
            ct);

        if (resp is null || resp.Length < 5) return null;
        return resp[4] == 0 ? null : resp[4];
    }

    private static DeviceKind? ReadDeviceKind(
        SafeFileHandle handle,
        byte reportId,
        int reportLen,
        byte devIdx,
        byte typeNameFeatureIdx,
        CancellationToken ct)
    {
        // Feature 0x0005, Function 2 = getDeviceType
        var resp = SendRequest(handle, reportId, reportLen, devIdx, typeNameFeatureIdx, functionId: 0x02, [], ct);
        if (resp is null || resp.Length < 5) return null;

        return resp[4] switch
        {
            0 or 2 => DeviceKind.Keyboard, // 0 = Keyboard, 2 = Numpad
            3 or 4 or 5 => DeviceKind.Mouse, // 3 = Mouse, 4 = Trackpad, 5 = Trackball
            _ => null
        };
    }

    private static string ReadDeviceName(
        SafeFileHandle handle,
        byte reportId,
        int reportLen,
        byte devIdx,
        byte typeNameFeatureIdx,
        CancellationToken ct)
    {
        // Function 0 = getCount
        var countResp = SendRequest(handle, reportId, reportLen, devIdx, typeNameFeatureIdx, functionId: 0x00, [], ct);
        if (countResp is null || countResp.Length < 5) return string.Empty;

        var totalLen = Math.Min((int)countResp[4], 48);
        if (totalLen <= 0) return string.Empty;

        var sb = new StringBuilder(totalLen);
        var chunkMax = reportLen - 4;
        for (var offset = 0; offset < totalLen; offset += chunkMax)
        {
            // Function 1 = getName(charIndex)
            var resp = SendRequest(handle, reportId, reportLen, devIdx, typeNameFeatureIdx, functionId: 0x01, [(byte)offset], ct);
            if (resp is null || resp.Length <= 4) break;

            var take = Math.Min(chunkMax, totalLen - offset);
            for (var i = 0; i < take && 4 + i < resp.Length; i++)
            {
                var b = resp[4 + i];
                if (b == 0) break;
                if (b >= 0x20 && b <= 0x7E) sb.Append((char)b);
            }
        }
        return sb.ToString().Trim();
    }

    private static bool TryReadUnifiedBattery(
        SafeFileHandle handle,
        byte reportId,
        int reportLen,
        byte devIdx,
        CancellationToken ct,
        out int percent,
        out bool charging)
    {
        percent = 0;
        charging = false;

        var idx = GetFeatureIndex(handle, reportId, reportLen, devIdx, FeatureUnifiedBattery, ct);
        if (idx is null) return false;

        // Feature 0x1004, Function 1 = get_status
        var resp = SendRequest(handle, reportId, reportLen, devIdx, idx.Value, functionId: 0x01, [], ct);
        if (resp is null || resp.Length < 7) return false;

        var soc = resp[4];
        var levelFlags = resp[5];
        var chargeState = resp[6];

        if (soc is > 0 and <= 100)
        {
            percent = soc;
        }
        else if (levelFlags != 0)
        {
            percent = (levelFlags & 0x08) != 0 ? 100
                    : (levelFlags & 0x04) != 0 ? 50
                    : (levelFlags & 0x02) != 0 ? 20
                    : 5;
        }
        else
        {
            return false;
        }

        charging = chargeState is 1 or 2 or 3;
        return true;
    }

    private static bool TryReadBatteryStatus(
        SafeFileHandle handle,
        byte reportId,
        int reportLen,
        byte devIdx,
        CancellationToken ct,
        out int percent,
        out bool charging)
    {
        percent = 0;
        charging = false;

        var idx = GetFeatureIndex(handle, reportId, reportLen, devIdx, FeatureBatteryStatus, ct);
        if (idx is null) return false;

        // Feature 0x1000, Function 0 = GetBatteryLevelStatus
        var resp = SendRequest(handle, reportId, reportLen, devIdx, idx.Value, functionId: 0x00, [], ct);
        if (resp is null || resp.Length < 7) return false;

        var soc = resp[4];
        if (soc > 100) return false;

        percent = soc;
        charging = resp[6] is 1 or 2 or 3 or 4;
        return true;
    }

    private static bool TryReadBatteryVoltage(
        SafeFileHandle handle,
        byte reportId,
        int reportLen,
        byte devIdx,
        CancellationToken ct,
        out int percent,
        out bool charging)
    {
        percent = 0;
        charging = false;

        var idx = GetFeatureIndex(handle, reportId, reportLen, devIdx, FeatureBatteryVoltage, ct);
        if (idx is null) return false;

        // Feature 0x1001, Function 0 = getBatteryVoltage
        var resp = SendRequest(handle, reportId, reportLen, devIdx, idx.Value, functionId: 0x00, [], ct);
        if (resp is null || resp.Length < 7) return false;

        var mv = (resp[4] << 8) | resp[5];
        if (mv < 900 || mv > 5000) return false;

        charging = (resp[6] & 0x80) != 0;

        // Standard discharge approximation: AA/AAA (~1100-1500mV) vs Li-ion (~3500-4180mV)
        if (mv < 2000)
        {
            percent = (int)Math.Round(Math.Clamp((mv - 1100.0) / 400.0, 0.0, 1.0) * 100.0);
        }
        else
        {
            percent = (int)Math.Round(Math.Clamp((mv - 3500.0) / 680.0, 0.0, 1.0) * 100.0);
        }
        return true;
    }

    private static byte[]? SendRequest(
        SafeFileHandle handle,
        byte reportId,
        int reportLen,
        byte devIdx,
        byte featureIndex,
        byte functionId,
        byte[] parameters,
        CancellationToken ct)
    {
        var req = new byte[reportLen];
        req[0] = reportId;
        req[1] = devIdx;
        req[2] = featureIndex;
        req[3] = (byte)((functionId << 4) | (SwId & 0x0F));
        Array.Copy(parameters, 0, req, 4, Math.Min(parameters.Length, reportLen - 4));

        if (!Win32Hid.WriteWithTimeout(handle, req, SlotTimeoutMs, ct, out _))
        {
            return null;
        }

        var deadline = Environment.TickCount64 + SlotTimeoutMs;
        var resp = new byte[reportLen];

        for (var attempt = 0; attempt < 6; attempt++)
        {
            var remaining = (int)(deadline - Environment.TickCount64);
            if (remaining <= 0) break;

            if (!Win32Hid.ReadWithTimeout(handle, resp, remaining, ct, out var bytesRead, out _))
            {
                return null;
            }
            if (bytesRead < 5) continue;
            if (resp[0] != ReportIdShort && resp[0] != ReportIdLong) continue;
            if (resp[1] != devIdx) continue;

            // HID++ 1.0/2.0 error report
            if (resp[2] == 0x8F || resp[2] == 0xFF)
            {
                return null;
            }

            if (resp[2] == featureIndex && (resp[3] & 0x0F) == SwId)
            {
                return resp;
            }
        }

        return null;
    }
}
