using LaptopDiagnostics.Contracts;
using System.Globalization;
using Finding = LaptopDiagnostics.Domain.Finding;

namespace LaptopDiagnostics.Infrastructure;

public static class ReportView
{
    public const string Missing = "Brak danych";
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    public static string BenchmarkUnit(string unit) => unit == "units/s" ? "jedn./s" : unit;

    public static string CheckedMemory(long bytes) => bytes >= 1073741824L
        ? $"{(bytes / 1073741824m).ToString("0.##########", Polish)} GiB"
        : $"{(bytes / 1048576m).ToString("0.##########", Polish)} MiB";

    public static string DiskHealthStatus(HardwareReading<int> reading)
    {
        if (!reading.TryGetValue(out var code)) return State(reading.Status);
        var label = code switch
        {
            0 => "Sprawny", 1 => "Ostrzeżenie", 2 => "Uszkodzony", 5 => "Nieznany",
            _ => $"Nieznany (kod {code})"
        };
        return label + (reading.Quality == ReadingQuality.Suspect ? " ⚠ wymaga weryfikacji" : "");
    }

    private static string TemperatureSource(string source) => source switch
    {
        "Win32_PerfFormattedData_Counters_ThermalZoneInformation" => "Strefa termiczna — licznik Windows",
        "MSAcpi_ThermalZoneTemperature" or "ACPI" => "Strefa termiczna — ACPI",
        _ => "Strefa termiczna — inne źródło"
    };

    private static string SampleCount(int count) => count + (count == 1 ? " próbka" :
        count % 10 is >= 2 and <= 4 && count % 100 is not (>= 12 and <= 14) ? " próbki" : " próbek");

    public static IEnumerable<(string Label, string Value)> TemperatureRows(IEnumerable<ThermalZone> zones)
    {
        foreach (var group in zones.GroupBy(z => z.Source))
        {
            var samples = group.SelectMany(z => z.Samples).ToArray();
            var valid = samples.Where(s => s.Status == ReadingStatus.Ok).ToArray();
            var parts = new List<string>();
            if (valid.Length > 0)
            {
                var min = valid.Min(s => s.Value);
                var max = valid.Max(s => s.Value);
                string Number(double value) => value.ToString("0.##", Polish);
                parts.Add(min == max ? $"{Number(min)} °C" : $"{Number(min)}–{Number(max)} °C");
            }
            var unavailable = samples.Where(s => s.Status != ReadingStatus.Ok)
                .GroupBy(s => s.Status).ToArray();
            foreach (var status in unavailable)
                parts.Add(State(status.Key) + (status.Count() == samples.Length ? "" : $" ({SampleCount(status.Count())})"));
            if (parts.Count == 0) parts.Add(Missing);
            parts.Add(SampleCount(samples.Length));
            if (group.Count() > 1) parts.Add($"liczba stref: {group.Count()}");
            // Preserve the recorded quality flags, including historical reports.
            if (valid.Length > 0 && valid.All(s => s.Value == valid[0].Value) &&
                valid.Any(s => s.QualityReason.HasFlag(QualityReason.ConstantOverSamples)))
                parts.Add("wartość stała");
            if (valid.Any(s => s.Quality == ReadingQuality.Suspect))
                parts[^1] += " ⚠ wymaga weryfikacji";
            yield return (TemperatureSource(group.Key), string.Join(" · ", parts));
        }
    }

    public static string FindingText(Finding finding)
    {
        var value = finding.RuleId switch
        {
            "DISK-WINDOWS-UNHEALTHY" => "Uszkodzony",
            "DISK-WINDOWS-WARNING" => "Ostrzeżenie",
            _ => finding.Value + finding.Unit
        };
        var description = string.IsNullOrWhiteSpace(value) ? finding.Description : $"{finding.Description}: {value}";
        var source = finding.Source.Replace("Windows HealthStatus", "stan dysku wg Windows", StringComparison.Ordinal);
        return description + (string.IsNullOrWhiteSpace(source) ? "" : $" ({source})");
    }
    public static string Pattern(MemoryPattern pattern) => pattern switch
    {
        MemoryPattern.Zero => "00",
        MemoryPattern.Ones => "FF",
        MemoryPattern.Alternating => "AA/55",
        MemoryPattern.Address => "indeks XOR ziarno",
        _ => pattern.ToString()
    };

    public static string Warnings(CriticalWarning flags)
    {
        if (flags == CriticalWarning.None) return "Brak (0x00)";
        var labels = Enum.GetValues<CriticalWarning>().Where(w => (flags & w) != 0).Select(w => w switch
        {
            CriticalWarning.SpareLow => "niska rezerwa",
            CriticalWarning.Temperature => "temperatura",
            CriticalWarning.Reliability => "niezawodność",
            CriticalWarning.ReadOnly => "tylko odczyt",
            CriticalWarning.BackupFailed => "podtrzymanie pamięci",
            CriticalWarning.PersistentMemory => "pamięć trwała",
            _ => "bit zarezerwowany"
        });
        return $"{string.Join(", ", labels)} (0x{(byte)flags:X2})";
    }

    public static string State(ReadingStatus status) => status switch
    {
        ReadingStatus.AccessDenied => "Wymaga uprawnień administratora",
        ReadingStatus.Failed => "Błąd",
        _ => Missing
    };

    public static string Read<T>(HardwareReading<T>? field, string unit = "") where T : notnull
    {
        if (field == null) return Missing;
        if (!field.TryGetValue(out var value) || value is null) return State(field.Status);
        string text = value switch
        {
            MemoryCapacity m => $"{m.Bytes / 1073741824m:0.##} GiB",
            double number => number.ToString("0.##"),
            bool flag => flag ? "Tak" : "Nie",
            _ => value.ToString() ?? Missing
        };
        return text + unit + (field.Quality == ReadingQuality.Suspect ? " ⚠ wymaga weryfikacji" : "");
    }

    public static string Power(PowerSnapshot power)
    {
        string supply = power.ACLineStatus switch { 1 => "Zasilacz", 0 => "Bateria", _ => Missing };
        string mode = power.EffectiveOverlayScheme?.ToString() switch
        {
            "961cc777-2547-4f9d-8174-7d86181b8a7a" => "Najlepsza efektywność",
            "ded574b5-45a0-4f42-8737-46345c09c238" => "Najlepsza wydajność",
            "00000000-0000-0000-0000-000000000000" => "Zrównoważony",
            var other => other ?? Missing
        };
        return $"{supply} · {mode}";
    }

    public static string BenchmarkState(BenchmarkResult b) => b.Reason switch
    {
        BenchmarkReason.AccessDenied => State(ReadingStatus.AccessDenied),
        BenchmarkReason.DataMismatch => "Niezgodność danych ⚠ wymaga weryfikacji",
        _ => b.Status switch
        {
            BenchmarkStatus.Completed => "Ukończono",
            BenchmarkStatus.Skipped => "Pominięto",
            BenchmarkStatus.Cancelled => "Anulowano",
            _ => "Błąd"
        }
    };

    public static IEnumerable<(string Label, string Value)> Configuration(DeviceInventory i)
    {
        yield return ("Urządzenie", $"{Read(i.Device.Manufacturer)} · {Read(i.Device.Model)} · {Read(i.Device.SystemFamily)}");
        yield return ("Windows", $"{Read(i.Windows.Caption)} · {Read(i.Windows.Version)} · {Read(i.Windows.BuildNumber)} · {Read(i.Windows.OSArchitecture)}");
        if (i.Processors.Status != ReadingStatus.Ok) yield return ("CPU", State(i.Processors.Status));
        foreach (var p in i.Processors.Items)
            yield return ("CPU", $"{Read(p.Name)} · rdzenie {Read(p.NumberOfCores)} · wątki {Read(p.NumberOfLogicalProcessors)} · {Read(p.MaxClockSpeed, " MHz")}");
        yield return ("RAM", $"{Read(i.Memory.ModuleTotal)} · widoczna dla systemu {Read(i.Memory.SystemVisible)}");
        if (i.Memory.Modules.Status != ReadingStatus.Ok) yield return ("Moduły", State(i.Memory.Modules.Status));
        int moduleNumber = 0;
        foreach (var m in i.Memory.Modules.Items)
            yield return ($"Moduł RAM {++moduleNumber}", $"{Read(m.DeviceLocator)} · bank {Read(m.BankLabel)} · {Read(m.Manufacturer)} · {Read(m.PartNumber)} · {Read(m.Capacity)} · {Read(m.ConfiguredClockSpeed, " MHz")}");
        if (i.Graphics.Status != ReadingStatus.Ok) yield return ("GPU", State(i.Graphics.Status));
        foreach (var g in i.Graphics.Items)
            yield return ("GPU", $"{Read(g.Name)} · sterownik {Read(g.DriverVersion)}");
        if (i.Disks.Disks.Status != ReadingStatus.Ok) yield return ("Dyski", State(i.Disks.Disks.Status));
        foreach (var d in i.Disks.Disks.Items.Where(d => d.Role == DiskRole.Internal))
            yield return ("Dysk", Disk(d));
    }

    public static string Disk(PhysicalDisk d)
    {
        var bus = d.BusType.TryGetValue(out var code) ? code switch
        {
            3 => "ATA",
            7 => "USB",
            8 => "RAID",
            10 => "SAS",
            11 => "SATA",
            12 => "SD",
            13 => "MMC",
            17 => "NVMe",
            _ => code.ToString()
        } : Read(d.BusType);
        var name = Read(d.FriendlyName);
        var model = Read(d.Model);
        return $"{(name == model ? name : name + " · " + model)} · {Read(d.Size)} · {bus}";
    }

    public static string DiskRoleLabel(DiskRole role) => role switch
    {
        DiskRole.AgentDisk => "Nośnik agenta",
        DiskRole.ExternalUsb => "Zewnętrzny USB",
        DiskRole.Undetermined => "Rola nieustalona",
        _ => "Wewnętrzny"
    };
}
