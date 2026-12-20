using System.Text.Json;
using LaptopDiagnostics.Domain;
using C = LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Application;

public static class DeviceHistory
{
    public static string Mask(string? value) => string.IsNullOrEmpty(value) ? "—" :
        value.Length <= 4 ? "••••" : "••••" + value[^4..];

    public static bool CanAssign(AssignmentStatus status, Guid? deviceId, string? reason) =>
        status == AssignmentStatus.PendingIdentification && deviceId == null && ValidReason(reason);

    public static bool ValidReason(string? reason) => reason?.Trim().Length is >= 1 and <= 500;

    public static C.DiagnosticReport Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ReportCanonicalization.Read(doc.RootElement);
    }

    public static IReadOnlyList<IdentifierKey> Keys(C.DeviceInventory inventory) =>
        DeviceMatching.Keys(Text(inventory.Identifiers.SmbiosUuid), Text(inventory.Device.Manufacturer),
            Text(inventory.Identifiers.SerialNumber));

    public static string? Text(C.HardwareReading<string> field) =>
        field.TryGetValue(out var value) ? value?.Trim() : null;

    public static bool? MatchIdentifier(C.DeviceInventory inventory, Device device, IdentifierKind kind)
    {
        var key = Keys(inventory).SingleOrDefault(k => k.Kind == kind);
        if (key == null || !device.Identifiers.Any(i => i.Kind == kind)) return null;
        return device.Identifiers.Any(i => DeviceMatching.Same(i, key));
    }

    // Compare components as a multiset. The enumeration order and disk numbers may change.
    private static bool IsInternalDisk(JsonElement item) =>
        item.TryGetProperty("role", out var role) && role.ValueKind == JsonValueKind.String &&
        role.GetString() == nameof(C.DiskRole.Internal);

    public static string InternalDisksJson(JsonElement items) =>
        JsonSerializer.Serialize(items.EnumerateArray().Where(IsInternalDisk).ToArray());

    public static string[] Components(string json, bool disks)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Where(item => !disks || IsInternalDisk(item)).Select(item =>
        {
            string? Field(string key) => item.TryGetProperty(key, out var field)
                && field.TryGetProperty("status", out var state) && state.GetString() == "Ok"
                ? field.GetProperty("value").GetString()?.Trim() : null;
            if (!disks) return Field("name") ?? "—";
            string name = Field("model") ?? Field("friendlyName") ?? "—";
            if (item.TryGetProperty("size", out var size) && size.GetProperty("status").GetString() == "Ok"
                && size.GetProperty("value") is { ValueKind: JsonValueKind.Object } capacity
                && ulong.TryParse(capacity.GetProperty("bytes").GetString(), out var bytes))
                name += $" ({bytes / 1_000_000_000m:0.##} GB)";
            return name;
        }).Order(StringComparer.Ordinal).ToArray();
    }

    public static IReadOnlyList<ComponentChange> Changes(HardwareSnapshot before, HardwareSnapshot after)
    {
        List<ComponentChange> result = [];
        void Compare(string name, string? a, string? b)
        {
            if (a != b) result.Add(new(name, a ?? "—", b ?? "—"));
        }
        static string? Ram(decimal? bytes) => bytes is null ? null : $"{bytes / 1073741824m:0.##} GiB";
        Compare("RAM", Ram(before.RamBytes), Ram(after.RamBytes));
        Compare("Moduły RAM", before.RamModuleCount?.ToString(), after.RamModuleCount?.ToString());
        Compare("CPU", before.CpuName, after.CpuName);
        Compare("Rdzenie", before.CpuCores?.ToString(), after.CpuCores?.ToString());
        Compare("Wątki", before.CpuThreads?.ToString(), after.CpuThreads?.ToString());
        Compare("GPU", string.Join(", ", Components(before.GraphicsJson, false)), string.Join(", ", Components(after.GraphicsJson, false)));
        Compare("Dyski", string.Join(", ", Components(before.DisksJson, true)), string.Join(", ", Components(after.DisksJson, true)));
        return result;
    }
}

public record ComponentChange(string Component, string Before, string After);
