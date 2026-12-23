using System.Globalization;

namespace LaptopDiagnostics.Domain;

public static class AssessmentRuleSet
{
    // D32: każda granica to hipoteza do walidacji w S13.
    public const string Version = "1.1";
    public const int BatteryD = 40, BatteryC = 60, BatteryB = 80, SuspectHealth = 100;
    public const int WearB = 50, WearC = 80, WearD = 100;
    public const int MinDevices = 5, LowRatio = 85, VeryLowRatio = 70;
    public const int AllowedErrors = 0;
    public const double HealthTolerance = 0.000001;

    private static readonly (int Bit, string Id, Impact Impact, string Description)[] WarningBits =
    [
        (3, "READONLY", Impact.E, "Dysk w trybie tylko do odczytu"),
        (0, "SPARE", Impact.D, "Rezerwa poniżej progu kontrolera"),
        (2, "RELIABILITY", Impact.D, "Spadek niezawodności"),
        (4, "BACKUP", Impact.D, "Awaria kopii pamięci ulotnej"),
        (1, "TEMP", Impact.Warning, "Ostrzeżenie temperatury, możliwe zjawisko chwilowe")
    ];

    public static TechnicalAssessment Evaluate(AssessmentInput input, IReadOnlyList<CpuComparison> comparisons,
        DateTimeOffset at)
    {
        var findings = new List<Finding>();
        var missing = new List<string>();
        var notes = new List<string>();
        bool anyDiskStatus = false;
        int number = 0;
        foreach (var disk in input.Disks.Where(d => d.Internal))
        {
            string label = $"Dysk {++number}";
            string smart = label + " · NVMe SMART 02h";
            bool known = disk.Smart != null || disk.Wear.HasValue || disk.HealthStatus is 0 or 1 or 2;
            if (!known) notes.Add($"{label} · brak danych o stanie");
            anyDiskStatus |= known;
            if (disk.HealthStatus is 1 or 2)
            {
                bool bad = disk.HealthStatus == 2;
                findings.Add(new("DISK-WINDOWS-" + (bad ? "UNHEALTHY" : "WARNING"), bad ? Impact.D : Impact.Warning,
                    label + " · Windows HealthStatus", "Stan zgłaszany przez Windows",
                    bad ? "Unhealthy" : "Warning", bad ? "= 2" : "= 1", ""));
            }
            if (disk.Smart is { } log)
            {
                foreach (var bit in WarningBits)
                    if ((log.WarningBits & (1 << bit.Bit)) != 0)
                        findings.Add(new("DISK-NVME-" + bit.Id, bit.Impact, smart + " · Critical Warning",
                            bit.Description, $"0x{log.WarningBits:X2}", $"bit {bit.Bit} = 1", ""));
                if (log.MediaErrors > AllowedErrors)
                    findings.Add(new("DISK-NVME-MEDIA", Impact.D, smart, "Błędy nośnika i integralności danych",
                        log.MediaErrors.ToString(), $"> {AllowedErrors}", ""));
            }
            if ((disk.Smart?.Used ?? disk.Wear) is ulong wear)
            {
                string source = disk.Smart != null ? smart + " · Percentage Used"
                    : label + " · Windows Storage Wear (niższa wiarygodność)";
                if (disk.Smart == null) notes.Add($"{source} · {wear}%");
                if (wear >= WearB)
                {
                    var (impact, threshold) = wear >= WearD ? (Impact.D, WearD) :
                        wear >= WearC ? (Impact.C, WearC) : (Impact.B, WearB);
                    findings.Add(new("DISK-WEAR", impact, source, "Zużycie dysku", wear.ToString(), $"≥ {threshold}", "%"));
                }
            }
        }
        if (!anyDiskStatus) missing.Add("Nie ustalono stanu żadnego dysku wewnętrznego.");

        number = 0;
        foreach (var battery in input.Batteries)
        {
            string source = $"Bateria {++number} · WMI";
            if (battery.Relative != false || battery.Health is not double health || !double.IsFinite(health) ||
                health <= 0 || !battery.Reliable)
            {
                missing.Add($"{source} · " + (battery.Relative == true ? "pojemność względna" : "brak wiarygodnej kondycji"));
                continue;
            }
            if (health > SuspectHealth)
                findings.Add(new("BATTERY-SUSPECT", Impact.Warning, source, "Kondycja baterii wymaga weryfikacji (Suspect)",
                    Percent(health), $"> {SuspectHealth}", "%"));
            else if (health < BatteryB)
            {
                var (impact, threshold) = health < BatteryD ? (Impact.D, BatteryD) :
                    health < BatteryC ? (Impact.C, BatteryC) : (Impact.B, BatteryB);
                findings.Add(new("BATTERY-HEALTH", impact, source, "Kondycja baterii", Percent(health), $"< {threshold}", "%"));
            }
        }
        if (!input.Cpu.Any(m => m.Completed)) missing.Add("Brak ukończonego testu CPU-ST lub CPU-MT.");
        foreach (var test in input.Cpu.Where(t => t.BadChecksums > AllowedErrors))
            findings.Add(new("CPU-CHECKSUM", Impact.E, test.Method, "Próby z niezgodną sumą kontrolną",
                test.BadChecksums.ToString(), $"> {AllowedErrors}", ""));
        if (input.RamMismatches > AllowedErrors)
            findings.Add(new("RAM-INTEGRITY", Impact.E, "RAM-INT", "Niezgodności danych w badanym buforze",
                input.RamMismatches.ToString(), $"> {AllowedErrors}", ""));
        if (input.EfficiencyMethods.Count > 0)
            findings.Add(new("POWER-EFFICIENCY", Impact.Warning, string.Join(", ", input.EfficiencyMethods),
                "Tryb zasilania Windows podczas pomiaru", "Najlepsza efektywność energetyczna", "", ""));
        foreach (var c in comparisons)
        {
            if (c.Ratio is not double ratio || ratio >= LowRatio) continue;
            bool low = ratio < VeryLowRatio;
            findings.Add(new("CPU-GROUP", Impact.Warning, c.Method,
                low ? "Wydajność znacznie obniżona — sprawdź temperatury, zasilanie i tryb zasilania"
                    : "Potencjalnie obniżona wydajność",
                Percent(ratio), $"< {(low ? VeryLowRatio : LowRatio)}", "%"));
        }

        var ordered = findings.OrderByDescending(f => f.Impact).ToArray();
        var grade = ordered.FirstOrDefault()?.Impact switch
        {
            Impact.E => TechnicalGrade.E,
            Impact.D => TechnicalGrade.D,
            _ when missing.Count > 0 => TechnicalGrade.Unverified,
            Impact.C => TechnicalGrade.C,
            Impact.B => TechnicalGrade.B,
            _ => TechnicalGrade.A
        };
        return new(input.ReportId, Version, grade, at.ToUniversalTime(),
            new(ordered, missing, comparisons, notes, "nie oceniono"));
    }

    private static string Percent(double value) => value.ToString("0.########", CultureInfo.GetCultureInfo("pl-PL"));
}
