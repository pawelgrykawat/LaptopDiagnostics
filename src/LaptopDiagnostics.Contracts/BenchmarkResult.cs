namespace LaptopDiagnostics.Contracts;

public enum BenchmarkStatus { Completed, Skipped, Failed, Cancelled }
public enum BenchmarkReason
{
    ChecksumMismatch, TooFewValidTrials, InsufficientMemory, AllocationFailure, ExecutionError,
    Disabled, UnsafeVolume, UnknownDisk, UnsupportedBus, InsufficientSpace, InvalidSector,
    DataMismatch, TimeLimit, IncompleteWrite, AccessDenied
}

public enum DiskCleanup { NoFile, Removed, Failed }
public sealed record DiskContext(string Volume, int FileBytes, int BlockBytes, long? FreeBytes = null,
    string? Model = null, int? BusType = null, int? MediaType = null, int? LogicalSector = null,
    int? PhysicalSector = null, double? TemperatureBefore = null, double? TemperatureAfter = null,
    DiskCleanup Cleanup = DiskCleanup.NoFile, TimeSpan PhaseDuration = default)
{
    public int? MismatchedBlocks { get; init; }
}
public enum MemoryPattern { Zero, Ones, Alternating, Address }

public sealed record PowerSnapshot(byte? ACLineStatus = null, byte? BatteryFlag = null,
    bool? BatterySaver = null, Guid? Scheme = null, string? PlanName = null)
{
    public Guid? EffectiveOverlayScheme { get; init; }
}

public sealed record BenchmarkContext(DateTimeOffset StartedUtc, string AgentVersion, int Threads,
    int? BufferBytes, PowerSnapshot Power, IReadOnlyList<HardwareReading<double>> Before,
    IReadOnlyList<HardwareReading<double>> After)
{
    public DiskContext? Disk { get; init; }
}

public sealed record BenchmarkTrial(double Value, TimeSpan Elapsed, BenchmarkReason? Rejection = null)
{
    public bool Valid => Rejection == null;
}

public sealed record KernelTimes(double IntegerMs, double MandelbrotMs, double SortMs)
{
    public double TotalMs => IntegerMs + MandelbrotMs + SortMs;
    public double? IntegerShare => Share(IntegerMs);
    public double? MandelbrotShare => Share(MandelbrotMs);
    public double? SortShare => Share(SortMs);

    private double? Share(double milliseconds) => TotalMs > 0 ? milliseconds / TotalMs : null;
}

public sealed record PatternCheck(MemoryPattern Pattern, long CheckedBytes, long Mismatches,
    IReadOnlyList<long> FirstByteOffsets, TimeSpan Elapsed);

public sealed record BenchmarkResult(string MethodId, string MethodVersion, string Unit,
    BenchmarkContext Context, BenchmarkStatus Status, BenchmarkReason? Reason,
    IReadOnlyList<BenchmarkTrial> Trials, double? Median, double? Min, double? Max,
    KernelTimes? Warmup = null, IReadOnlyList<PatternCheck>? Checks = null)
{
    public int ValidTrials => Trials.Count(t => t.Valid);
    public double? RelativeSpread => Median > 0 ? (Max - Min) / Median : null;
}
