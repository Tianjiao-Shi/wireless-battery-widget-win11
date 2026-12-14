using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WirelessBatteryWidget.Services;

public sealed class Hid24GProvider : IDeviceBatteryProvider
{
    public string Name => "2.4G HID";

    public async Task<ProviderResult> ReadAsync(CancellationToken cancellationToken)
    {
        return await Task.Run(() => ReadCore(cancellationToken), cancellationToken);
    }

    private static ProviderResult ReadCore(CancellationToken cancellationToken)
    {
        var diagnostics = new List<string>();
        var rules = LoadRules(diagnostics);
        if (rules.Count == 0)
        {
            diagnostics.Add("Hid24GProvider: no device rules loaded.");
            return new ProviderResult([], diagnostics);
        }

        var interfaces = Win32Hid.EnumerateVendorInterfaces(diagnostics);
        if (interfaces.Count == 0)
        {
            return new ProviderResult([], diagnostics);
        }

        // Order exact PID rules ahead of wildcard family rules; match each physical HID path at most once.
        var orderedRules = rules.OrderByDescending(r => r.Priority).ToList();
        var claimedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tasks = new List<Task<(DeviceBatteryReading? Reading, string? Diag)>>();

        foreach (var rule in orderedRules)
        {
            if (rule.UsagePage < Win32Hid.MinVendorUsagePage)
            {
                diagnostics.Add($"Skipped unsafe rule '{rule.Id}': UsagePage 0x{rule.UsagePage:X4} is below vendor-defined range (0xFF00).");
                continue;
            }

            foreach (var iface in interfaces)
            {
                if (claimedPaths.Contains(iface.DevicePath)) continue;
                if (!RuleMatchesInterface(rule, iface)) continue;

                claimedPaths.Add(iface.DevicePath);
                tasks.Add(Task.Run(() => QueryRule(rule, iface, cancellationToken), cancellationToken));
                break;
            }
        }

        if (tasks.Count == 0)
        {
            return new ProviderResult([], diagnostics);
        }

        try
        {
            Task.WaitAll(tasks.ToArray(), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            diagnostics.Add("Hid24GProvider: cancelled.");
        }

        var readings = new List<DeviceBatteryReading>();
        foreach (var t in tasks)
        {
            if (!t.IsCompletedSuccessfully) continue;
            var (reading, diag) = t.Result;
            if (!string.IsNullOrWhiteSpace(diag)) diagnostics.Add(diag);
            if (reading is not null) readings.Add(reading);
        }

        return new ProviderResult(readings, diagnostics);
    }

    private static bool RuleMatchesInterface(CompiledHidRule rule, HidInterfaceInfo iface)
    {
        if (iface.VendorId != rule.VendorId) return false;
        if (iface.UsagePage != rule.UsagePage) return false;
        if (rule.Usage.HasValue && iface.Usage != rule.Usage.Value) return false;

        if (rule.ProductIds is null) return true; // wildcard PID
        return rule.ProductIds.Contains(iface.ProductId);
    }

    private static (DeviceBatteryReading? Reading, string? Diag) QueryRule(
        CompiledHidRule rule,
        HidInterfaceInfo iface,
        CancellationToken cancellationToken)
    {
        using var handle = Win32Hid.OpenOverlapped(iface.DevicePath);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            return (null, $"{rule.Name}: CreateFile failed (Win32={err})");
        }

        var outLen = Math.Max(rule.ReportLength, (int)iface.OutputReportByteLength);
        var inLen = Math.Max(rule.ReportLength, (int)iface.InputReportByteLength);
        if (outLen <= 0 || inLen <= 0)
        {
            return (null, $"{rule.Name}: invalid report length (in={inLen}, out={outLen})");
        }

        var writeBuf = new byte[outLen];
        Array.Copy(rule.QueryBytes, 0, writeBuf, 0, Math.Min(rule.QueryBytes.Length, writeBuf.Length));

        if (!Win32Hid.WriteWithTimeout(handle, writeBuf, rule.TimeoutMs, cancellationToken, out var writeErr))
        {
            return (null, $"{rule.Name}: HID write failed ({writeErr})");
        }

        var deadline = Environment.TickCount64 + rule.TimeoutMs;
        var readBuf = new byte[inLen];

        // Read up to 4 reports within the timeout window to skip any unrelated queued input report.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var remaining = (int)(deadline - Environment.TickCount64);
            if (remaining <= 0) break;

            if (!Win32Hid.ReadWithTimeout(handle, readBuf, remaining, cancellationToken, out var bytesRead, out var readErr))
            {
                return (null, $"{rule.Name}: HID read timeout/failed ({readErr})");
            }

            if (bytesRead <= 0) continue;

            // Win32 ReadFile includes the leading 1-byte Report ID; normalize to payload offset 0 when ReportId == 0.
            ReadOnlySpan<byte> payload = (rule.ReportId == 0 && bytesRead > 1 && readBuf[0] == 0x00)
                ? readBuf.AsSpan(1, bytesRead - 1)
                : readBuf.AsSpan(0, bytesRead);

            if (!Matches(payload, rule.ResponseHeaderOffset, rule.ResponseHeaderBytes))
            {
                continue;
            }

            if (rule.ExtraMatchBytes is { Length: > 0 } &&
                !Matches(payload, rule.ExtraMatchOffset, rule.ExtraMatchBytes))
            {
                continue;
            }

            if (rule.BatteryOffset >= payload.Length || rule.ChargingOffset >= payload.Length)
            {
                return (null, $"{rule.Name}: payload too short ({payload.Length} bytes)");
            }

            var percent = payload[rule.BatteryOffset] & rule.BatteryMask;
            if (percent < 0 || percent > 100)
            {
                return (null, $"{rule.Name}: invalid battery value {percent}");
            }

            var isCharging = (payload[rule.ChargingOffset] & rule.ChargingMask) != 0;

            // For wildcard family rules, prefer the real USB product descriptor name when available.
            var displayName = (rule.ProductIds is null && !string.IsNullOrWhiteSpace(iface.ProductName))
                ? iface.ProductName
                : rule.Name;

            return (new DeviceBatteryReading(
                rule.Kind,
                displayName,
                "2.4G",
                percent,
                isCharging,
                rule.Priority), null);
        }

        return (null, $"{rule.Name}: no matching battery response within {rule.TimeoutMs}ms");
    }

    private static bool Matches(ReadOnlySpan<byte> payload, int offset, byte[] expected)
    {
        if (offset < 0 || offset + expected.Length > payload.Length) return false;
        for (var i = 0; i < expected.Length; i++)
        {
            if (payload[offset + i] != expected[i]) return false;
        }
        return true;
    }

    private static List<CompiledHidRule> LoadRules(List<string> diagnostics)
    {
        var merged = new Dictionary<string, CompiledHidRule>(StringComparer.OrdinalIgnoreCase);

        // 1. Embedded built-in rules
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("WirelessBatteryWidget.devices.json");
            if (stream is not null)
            {
                MergeRuleStream(stream, "embedded:devices.json", merged, diagnostics);
            }
        }
        catch (Exception ex)
        {
            diagnostics.Add($"Failed to load embedded devices.json: {ex.Message}");
        }

        // 2. Optional external overrides: app directory & LocalAppData
        var externalPaths = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "devices.json"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WirelessBatteryWidget", "devices.json")
        };

        foreach (var path in externalPaths)
        {
            if (!File.Exists(path)) continue;
            try
            {
                using var fs = File.OpenRead(path);
                MergeRuleStream(fs, path, merged, diagnostics);
            }
            catch (Exception ex)
            {
                diagnostics.Add($"Failed to load external '{path}': {ex.Message}");
            }
        }

        return merged.Values.ToList();
    }

    private static void MergeRuleStream(
        Stream stream,
        string sourceLabel,
        Dictionary<string, CompiledHidRule> target,
        List<string> diagnostics)
    {
        var doc = JsonSerializer.Deserialize<DeviceRuleFile>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });

        if (doc?.Devices is null) return;

        foreach (var dto in doc.Devices)
        {
            if (TryCompileRule(dto, out var compiled, out var err) && compiled is not null)
            {
                target[compiled.Id] = compiled;
            }
            else if (!string.IsNullOrWhiteSpace(err))
            {
                diagnostics.Add($"Rule error in {sourceLabel} ({dto.Id}): {err}");
            }
        }
    }

    private static bool TryCompileRule(DeviceRuleDto dto, out CompiledHidRule? compiled, out string? error)
    {
        compiled = null;
        error = null;

        if (string.IsNullOrWhiteSpace(dto.Id) || string.IsNullOrWhiteSpace(dto.Name))
        {
            error = "missing id or name";
            return false;
        }

        var kind = dto.Kind?.Trim().ToLowerInvariant() switch
        {
            "keyboard" => DeviceKind.Keyboard,
            "mouse" => DeviceKind.Mouse,
            _ => (DeviceKind?)null
        };
        if (kind is null)
        {
            error = $"unknown kind '{dto.Kind}'";
            return false;
        }

        if (!TryParseUShort(dto.VendorId, out var vid) ||
            !TryParseUShort(dto.UsagePage, out var usagePage))
        {
            error = "invalid vendorId or usagePage";
            return false;
        }

        HashSet<ushort>? pidSet = null;
        if (dto.ProductIds is { Count: > 0 })
        {
            pidSet = [];
            foreach (var rawPid in dto.ProductIds)
            {
                if (!TryParseUShort(rawPid, out var p))
                {
                    error = $"invalid productIds entry '{rawPid}'";
                    return false;
                }
                pidSet.Add(p);
            }
        }
        else if (!string.IsNullOrWhiteSpace(dto.ProductId) && dto.ProductId.Trim() != "*")
        {
            if (!TryParseUShort(dto.ProductId, out var singlePid))
            {
                error = $"invalid productId '{dto.ProductId}'";
                return false;
            }
            pidSet = [singlePid];
        }

        ushort? usage = null;
        if (!string.IsNullOrWhiteSpace(dto.Usage) && dto.Usage.Trim() != "*")
        {
            if (!TryParseUShort(dto.Usage, out var parsedUsage))
            {
                error = $"invalid usage '{dto.Usage}'";
                return false;
            }
            usage = parsedUsage;
        }

        if (!TryParseHexBytes(dto.QueryHex, out var queryBytes) ||
            !TryParseHexBytes(dto.ResponseHeaderHex, out var respHeaderBytes))
        {
            error = "invalid queryHex or responseHeaderHex";
            return false;
        }

        byte[]? extraMatch = null;
        if (!string.IsNullOrWhiteSpace(dto.ExtraMatchHex) && !TryParseHexBytes(dto.ExtraMatchHex, out extraMatch))
        {
            error = "invalid extraMatchHex";
            return false;
        }

        var batteryMask = TryParseByte(dto.BatteryMask, out var bm) ? bm : (byte)0xFF;
        var chargingMask = TryParseByte(dto.ChargingMask, out var cm) ? cm : (byte)0xFF;
        var defaultPriority = pidSet is null ? 90 : 105;

        compiled = new CompiledHidRule(
            dto.Id.Trim(),
            dto.Name.Trim(),
            kind.Value,
            vid,
            pidSet,
            usagePage,
            usage,
            dto.ReportId,
            dto.ReportLength > 0 ? dto.ReportLength : 65,
            queryBytes,
            dto.ResponseHeaderOffset,
            respHeaderBytes,
            dto.ExtraMatchOffset,
            extraMatch,
            dto.BatteryOffset,
            batteryMask,
            dto.ChargingOffset,
            chargingMask,
            dto.TimeoutMs > 0 ? dto.TimeoutMs : 1500,
            dto.Priority > 0 ? dto.Priority : defaultPriority);
        return true;
    }

    private static bool TryParseUShort(string? text, out ushort value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ushort.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }
        return ushort.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseByte(string? text, out byte value)
    {
        value = 0xFF;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return byte.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }
        return byte.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseHexBytes(string? text, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(text)) return false;
        var tokens = text.Split([' ', ',', '-', ':'], StringSplitOptions.RemoveEmptyEntries);
        var list = new List<byte>(tokens.Length);
        foreach (var raw in tokens)
        {
            var token = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? raw[2..] : raw;
            if (!byte.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                return false;
            }
            list.Add(b);
        }
        bytes = list.ToArray();
        return bytes.Length > 0;
    }

    private sealed record CompiledHidRule(
        string Id,
        string Name,
        DeviceKind Kind,
        ushort VendorId,
        HashSet<ushort>? ProductIds,
        ushort UsagePage,
        ushort? Usage,
        byte ReportId,
        int ReportLength,
        byte[] QueryBytes,
        int ResponseHeaderOffset,
        byte[] ResponseHeaderBytes,
        int ExtraMatchOffset,
        byte[]? ExtraMatchBytes,
        int BatteryOffset,
        byte BatteryMask,
        int ChargingOffset,
        byte ChargingMask,
        int TimeoutMs,
        int Priority);

    private sealed class DeviceRuleFile
    {
        [JsonPropertyName("devices")]
        public List<DeviceRuleDto>? Devices { get; set; }
    }

    private sealed class DeviceRuleDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Kind { get; set; }
        public string? VendorId { get; set; }
        public string? ProductId { get; set; }
        public List<string>? ProductIds { get; set; }
        public string? UsagePage { get; set; }
        public string? Usage { get; set; }
        public byte ReportId { get; set; }
        public int ReportLength { get; set; } = 65;
        public string? QueryHex { get; set; }
        public int ResponseHeaderOffset { get; set; }
        public string? ResponseHeaderHex { get; set; }
        public int ExtraMatchOffset { get; set; }
        public string? ExtraMatchHex { get; set; }
        public int BatteryOffset { get; set; }
        public string? BatteryMask { get; set; }
        public int ChargingOffset { get; set; }
        public string? ChargingMask { get; set; }
        public int TimeoutMs { get; set; } = 1500;
        public int Priority { get; set; }
    }
}
