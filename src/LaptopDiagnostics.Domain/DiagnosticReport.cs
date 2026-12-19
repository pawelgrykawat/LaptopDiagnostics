namespace LaptopDiagnostics.Domain;

public enum ImportChannel { File, Api }
public enum AssignmentStatus { Assigned, PendingIdentification }

public sealed class DiagnosticReport
{
    public required Guid ReportId { get; init; }
    public required string SchemaVersion { get; init; }
    public required string AgentVersion { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset ImportedAtUtc { get; init; }
    public ImportChannel Channel { get; init; }
    public required byte[] ContentHash { get; init; }
    public required byte[] OriginalBytes { get; init; }
    public required string ContentJson { get; init; }
    public Guid? DeviceId { get; set; }
    public Guid? ImportedByUserId { get; init; }
    public AssignmentStatus Status { get; set; }
    public required HardwareSnapshot Snapshot { get; init; }
    public required List<BenchmarkResult> Benchmarks { get; init; }
}

public sealed class HardwareSnapshot
{
    public Guid ReportId { get; init; }
    public string? Manufacturer { get; init; }
    public string? Model { get; init; }
    public string? Family { get; init; }
    public string? CpuName { get; init; }
    public int? CpuCores { get; init; }
    public int? CpuThreads { get; init; }
    public decimal? RamBytes { get; init; }
    public int? RamModuleCount { get; init; }
    public required string GraphicsJson { get; init; }
    public required string DisksJson { get; init; }
}

public sealed class BenchmarkResult
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid ReportId { get; init; }
    public required string MethodId { get; init; }
    public required string MethodVersion { get; init; }
    public required string Status { get; init; }
    public double? Median { get; init; }
    public required string Unit { get; init; }
    public double? RelativeSpread { get; init; }
    public int ValidTrials { get; init; }
    public bool? OnAcPower { get; init; }
    public Guid? PowerMode { get; init; }
}

public sealed class ReportImportConflict
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid ReportId { get; init; }
    public required byte[] ReceivedHash { get; init; }
    public ImportChannel Channel { get; init; }
    public DateTimeOffset ReceivedAtUtc { get; init; }
    public required byte[] OriginalBytes { get; init; }
}
