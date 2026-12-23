namespace LaptopDiagnostics.Domain;

public enum TechnicalGrade { A, B, C, D, E, Unverified }
public enum Impact { Warning, B, C, D, E }

public sealed record Finding(string RuleId, Impact Impact, string Source, string Description,
    string Value, string Threshold, string Unit);

public sealed record CpuComparison(string Method, string Version, string Unit, string Group,
    int Devices, double? GroupMedian, double? Result, double? Ratio, string? Reason);

public sealed record AssessmentDetails(IReadOnlyList<Finding> Findings, IReadOnlyList<string> Missing,
    IReadOnlyList<CpuComparison> Comparisons, IReadOnlyList<string> Notes, string VisualState, int? VisualVersion = null);

public sealed record TechnicalAssessment(Guid ReportId, string RuleVersion, TechnicalGrade Grade,
    DateTimeOffset AssessedAtUtc, AssessmentDetails Details)
{
    public long Id { get; init; }
}

public sealed record SmartData(byte WarningBits, byte Used, UInt128 MediaErrors);
public sealed record DiskEvidence(bool Internal, int? HealthStatus, SmartData? Smart, ulong? Wear);
public sealed record BatteryEvidence(bool? Relative, double? Health, bool Reliable = true);
public sealed record CpuTest(string Method, string Version, string Unit, bool Completed, double? Score,
    bool? OnAc, int BadChecksums);
public sealed record AssessmentInput(Guid ReportId, IReadOnlyList<DiskEvidence> Disks,
    IReadOnlyList<BatteryEvidence> Batteries, IReadOnlyList<CpuTest> Cpu, UInt128 RamMismatches,
    IReadOnlyList<string> EfficiencyMethods);
