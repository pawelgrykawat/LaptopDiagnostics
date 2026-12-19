using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Application;

public static class ReportCanonicalization
{
    private static readonly ReportJsonContext Context = new(new JsonSerializerOptions(ReportJsonContext.Default.Options)
    {
        WriteIndented = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    });

    public static DiagnosticReport Read(JsonElement root) =>
        root.Deserialize(Context.DiagnosticReport) ?? throw new JsonException();

    public static byte[] Hash(DiagnosticReport report)
    {
        // The contract fixes property order. Storage counters alone have dynamic dictionary keys.
        var diagnostics = report.Diagnostics with
        {
            DiskHealth = report.Diagnostics.DiskHealth.Select(OrderCounters).ToArray()
        };
        var canonical = report with { Diagnostics = diagnostics };
        return SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical, Context.DiagnosticReport));
    }

    private static DiskHealth OrderCounters(DiskHealth disk)
    {
        var reading = disk.Storage;
        if (reading.Value is null && reading.Status != ReadingStatus.Ok) return disk;
        if (reading.Value is null || reading.Status != ReadingStatus.Ok ||
            reading.ErrorMessage != null || reading.FailureReason != null || reading.UnavailableReason != null)
            throw new JsonException();
        var sorted = reading.Value.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value);
        return disk with
        {
            Storage = HardwareReading<IReadOnlyDictionary<string, HardwareReading<ulong>>>.Ok(
                reading.Source, sorted, reading.RawValue, reading.QualityReason)
        };
    }
}
