using LaptopDiagnostics.Domain;
using C = LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Application;

public static class AssessmentMapping
{
    private static readonly Guid Efficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");

    public static TechnicalAssessment Assess(Guid? device, string? cpuName, string contentJson,
        CpuReference reference, DateTimeOffset at)
    {
        var report = DeviceHistory.Read(contentJson);
        var results = report.Benchmarks.Results;
        var cpu = results.Where(b => b.MethodId is "CPU-ST" or "CPU-MT")
            .Select(b => new CpuTest(b.MethodId, b.MethodVersion, b.Unit,
                b.Status == C.BenchmarkStatus.Completed, b.Median,
                b.Context.Power.ACLineStatus switch { 0 => false, 1 => true, _ => null },
                ChecksumFailures(b))).ToArray();
        var onEfficiency = results.Where(b => b.Status != C.BenchmarkStatus.Skipped &&
                b.Context.Power.EffectiveOverlayScheme == Efficiency)
            .Select(b => b.MethodId).Distinct().ToArray();
        UInt128 mismatches = 0;
        foreach (var check in results.Where(b => b.MethodId == "RAM-INT").SelectMany(b => b.Checks ?? []))
            if (check is { Mismatches: > 0 }) mismatches += (UInt128)check.Mismatches;

        var battery = report.Diagnostics.Battery;
        var cells = battery.Batteries.Where(b => b != null).Select(Battery).ToList();
        // Win32_Battery can reveal presence even when the WMI capacity providers are unavailable.
        if (cells.Count == 0 && (battery.Estimates.Count > 0 || battery.Batteries.Count > 0))
            cells.Add(new(null, null));

        var health = report.Diagnostics.DiskHealth;
        var disks = Drives(report).Select((disk, i) => Disk(disk, i < health.Count ? health[i] : null)).ToList();

        var input = new AssessmentInput(report.ReportId, disks, cells, cpu, mismatches, onEfficiency);
        var comparisons = cpu.Select(c => reference.Compare(device, cpuName, c)).ToArray();
        return AssessmentRuleSet.Evaluate(input, comparisons, at);
    }

    // Keep repair costs aligned with the numbered drives in the assessment.
    public static IEnumerable<C.PhysicalDisk> Drives(C.DiagnosticReport report)
    {
        var health = report.Diagnostics.DiskHealth;
        foreach (var h in health) yield return h.Disk;
        foreach (var disk in report.Inventory.Disks.Disks.Items)
            if (!health.Any(d => d.Disk.Role == disk.Role && d.Disk.DeviceId.Value == disk.DeviceId.Value))
                yield return disk;
    }

    private static int ChecksumFailures(C.BenchmarkResult result)
    {
        // A rejected CPU warm-up stops the agent before any measured trials are appended.
        if (result.Trials.Count == 0 && result.Reason == C.BenchmarkReason.ChecksumMismatch) return 1;
        return result.Trials.Count(t => t.Rejection == C.BenchmarkReason.ChecksumMismatch);
    }

    private static T? Read<T>(C.HardwareReading<T>? reading) where T : struct =>
        reading is { Status: C.ReadingStatus.Ok, Quality: C.ReadingQuality.Normal } ? reading.Value : null;

    private static BatteryEvidence Battery(C.Battery battery)
    {
        var design = Read(battery.Design);
        var full = Read(battery.Full);
        double? health = battery.Health.Status == C.ReadingStatus.Ok ? battery.Health.Value : null;
        bool reliable = design > 0 && full > 0 && health > 0 &&
            Math.Abs(100d * full.Value / design.Value - health.Value) < AssessmentRuleSet.HealthTolerance &&
            (battery.Health.Quality == C.ReadingQuality.Normal || health > AssessmentRuleSet.SuspectHealth);
        return new(Read(battery.Relative), health, reliable);
    }

    public static bool Internal(C.PhysicalDisk disk) => disk.Role == C.DiskRole.Internal && Read(disk.BusType) != 7;

    private static DiskEvidence Disk(C.PhysicalDisk disk, C.DiskHealth? data)
    {
        SmartData? smart = data?.Smart is { Status: C.ReadingStatus.Ok, Quality: C.ReadingQuality.Normal, Value: { } log }
            ? new((byte)log.Warning, log.Used, log.MediaErrors) : null;
        ulong? wear = data?.Storage is { Status: C.ReadingStatus.Ok, Quality: C.ReadingQuality.Normal, Value: { } fields }
            && fields.TryGetValue("Wear", out var counter) ? Read(counter) : null;
        return new(Internal(disk), Read(disk.HealthStatus), smart, wear);
    }
}
