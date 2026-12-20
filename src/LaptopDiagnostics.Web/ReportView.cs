using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Web;

public static class ReportView
{
    public const string Missing = "Brak danych";
    public static string Pattern(MemoryPattern pattern) => pattern switch
    {
        MemoryPattern.Zero => "00", MemoryPattern.Ones => "FF",
        MemoryPattern.Alternating => "AA/55", MemoryPattern.Address => "indeks XOR ziarno",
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
        foreach (var m in i.Memory.Modules.Items)
            yield return ("Moduł RAM", $"{Read(m.DeviceLocator)} · {Read(m.Manufacturer)} · {Read(m.PartNumber)} · {Read(m.Capacity)} · {Read(m.ConfiguredClockSpeed, " MHz")}");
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
            3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA", 12 => "SD",
            13 => "MMC", 17 => "NVMe", _ => code.ToString()
        } : Read(d.BusType);
        return $"{Read(d.FriendlyName)} · {Read(d.Model)} · {Read(d.Size)} · {bus}";
    }

    public static string DiskRoleLabel(DiskRole role) => role switch
    {
        DiskRole.AgentDisk => "Nośnik agenta",
        DiskRole.ExternalUsb => "Zewnętrzny USB",
        DiskRole.Undetermined => "Rola nieustalona",
        _ => "Wewnętrzny"
    };
}
