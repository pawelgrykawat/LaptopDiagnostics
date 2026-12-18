using System.Text.Json.Serialization;

namespace LaptopDiagnostics.Contracts;

public sealed record DiagnosticReport(string SchemaVersion, Guid ReportId, DateTimeOffset CreatedAtUtc,
    AgentInfo Agent, RunContext RunContext, DeviceInventory Inventory, Diagnostics Diagnostics,
    BenchmarkReport Benchmarks)
{
    public const string CurrentSchema = "1.0";
}

public sealed record AgentInfo(string Version, string DotNetVersion, string ProcessArchitecture);
public enum AgentMedium { Usb, Internal, Network, Unknown }
public sealed record RunContext(bool IsAdministrator, AgentMedium AgentMedium);
public sealed record Diagnostics(BatteryReport Battery, IReadOnlyList<DiskHealth> DiskHealth,
    IReadOnlyList<ThermalZone> Temperatures);
public enum BenchmarkRunStatus { NotRun, Recorded, Failed }
public sealed record BenchmarkReport(BenchmarkRunStatus Status, IReadOnlyList<BenchmarkResult> Results);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters = [typeof(WideIntegerConverter<UInt128>), typeof(WideIntegerConverter<ulong>),
        typeof(WideIntegerConverter<long>)],
    UseStringEnumConverter = true, WriteIndented = true)]
[JsonSerializable(typeof(DiagnosticReport))]
public partial class ReportJsonContext : JsonSerializerContext;
