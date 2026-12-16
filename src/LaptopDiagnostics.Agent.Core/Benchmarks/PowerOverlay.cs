namespace LaptopDiagnostics.Agent.Core.Benchmarks;

public enum PowerMode { BestEfficiency, Balanced, BestPerformance, Unknown }

public static class PowerOverlay
{
    // Windows 11 power mode identifiers (GUID_POWER_MODE_*):
    // https://learn.microsoft.com/windows/win32/api/powrprof/nf-powrprof-powergetuserconfiguredacpowermode
    private static readonly Guid Efficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid Performance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    public static PowerMode Classify(Guid scheme) => scheme switch
    {
        _ when scheme == Efficiency => PowerMode.BestEfficiency,
        _ when scheme == Guid.Empty => PowerMode.Balanced,
        _ when scheme == Performance => PowerMode.BestPerformance,
        _ => PowerMode.Unknown
    };

    internal delegate uint Query(out Guid scheme);

    internal static Guid? Read(Query query)
    {
        try
        {
            return query(out Guid scheme) == 0 ? scheme : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }
}
