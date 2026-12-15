using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent;

internal sealed partial class ReportFormatter
{
    internal string Batteries(BatteryReport report)
    {
        if (report.Batteries.Count == 0 && report.Estimates.Count == 0 &&
            report.Problems.All(p => p.UnavailableReason == NotAvailableReason.SourceNotSupported))
            return "Brak baterii";

        var lines = new List<string>();
        foreach (var problem in report.Problems)
            lines.Add($"{problem.Source} — {FormatReading(problem, _ => "")}");
        int index = 0;
        foreach (var b in report.Batteries)
        {
            string unit = b.Relative.TryGetValue(out bool relative)
                ? relative ? " jedn. względnych" : " mWh" : $" (jednostka nieustalona — {YesNo(b.Relative)})";
            lines.Add(Lines($"Bateria {++index} — {Format(b.Manufacturer)} · {Format(b.DeviceName)}",
                $"Skład chemiczny: {Format(b.Chemistry)}",
                $"Projektowa: {FormatNumber(b.Design, unit)}",
                $"Pełna: {FormatNumber(b.Full, unit)}",
                $"Pozostała: {FormatNumber(b.Remaining, unit)}",
                $"Kondycja: {FormatReading(b.Health, h => $"{h:0.##} %")}",
                $"Cykle: {FormatNumber(b.Cycles)} · Napięcie: {FormatNumber(b.Voltage, " mV")}",
                $"Zasilanie zewnętrzne: {YesNo(b.Online)} · Ładowanie: {YesNo(b.Charging)} · Rozładowywanie: {YesNo(b.Discharging)}"));
        }
        foreach (var estimate in report.Estimates)
            lines.Add($"Naładowanie według Win32_Battery: {FormatNumber(estimate, " %")}");
        return Lines([.. lines]);
    }

    private string YesNo(HardwareReading<bool> value) => FormatReading(value, v => v ? "tak" : "nie");

    internal string Disks(IReadOnlyList<DiskHealth> disks)
    {
        var lines = new List<string>();
        int index = 0;
        foreach (var item in disks)
        {
            lines.Add($"Dysk {++index} — {Format(item.Disk.FriendlyName)}");
            if (item.Storage.UnavailableReason == NotAvailableReason.Excluded)
            {
                lines.Add("Pominięto SMART — " + (item.Disk.Role switch
                {
                    DiskRole.AgentDisk => "nośnik agenta",
                    DiskRole.ExternalUsb => "zewnętrzny USB",
                    _ => "nieustalona rola lub numer dysku"
                }));
                continue;
            }

            lines.Add(item.Smart is null ? "SMART SATA: niezweryfikowany na sprzęcie"
                : "NVMe SMART 02h — " + FormatReading(item.Smart, Smart));
            lines.Add("Windows Storage — " + (item.Storage.UnavailableReason switch
            {
                NotAvailableReason.EmptyCounters => "Windows nie udostępnia liczników dla tego dysku",
                NotAvailableReason.NoInstance => "Brak instancji licznika dla tego dysku",
                NotAvailableReason.AmbiguousInstance => "Wiele instancji licznika dla tego dysku",
                _ => FormatReading(item.Storage, fields =>
                Lines(StorageField("Temperatura", "Temperature", " °C"), StorageField("TemperatureMax", "TemperatureMax", " °C"),
                    StorageField("Zużycie (Wear)", "Wear", " %"), StorageField("Czas pracy", "PowerOnHours", " h"),
                    StorageField("Cykle start/stop", "StartStopCycleCount"), StorageField("Błędy odczytu", "ReadErrorsTotal"),
                    StorageField("Błędy zapisu", "WriteErrorsTotal"), StorageField("Nieskorygowane odczyty", "ReadErrorsUncorrected"),
                    StorageField("Nieskorygowane zapisy", "WriteErrorsUncorrected")))
            }));
            lines.Add("");

            string StorageField(string label, string key, string unit = "") =>
                $"{label}: {FormatReading(item.Storage.Value![key], v => $"{v}{unit}")}";
        }
        return lines.Count == 0 ? "Brak danych o dyskach" : Lines([.. lines]);
    }

    private string Smart(NvmeLog log)
    {
        string warning = log.Warning == 0 ? "0x00" :
            $"⚠ Dysk zgłasza ostrzeżenie (0x{(byte)log.Warning:X2}) " +
            string.Join(", ", Enum.GetValues<CriticalWarning>().Where(w => (log.Warning & w) != 0).Select(w => w switch
            {
                CriticalWarning.SpareLow => "niska rezerwa",
                CriticalWarning.Temperature => "temperatura",
                CriticalWarning.Reliability => "niezawodność",
                CriticalWarning.ReadOnly => "tylko odczyt",
                CriticalWarning.BackupFailed => "podtrzymanie pamięci",
                CriticalWarning.PersistentMemory => "pamięć trwała",
                _ => $"bit zastrzeżony 0x{(byte)w:X2}"
            }));
        return Lines($"Critical Warning: {warning}", $"Temperatura: {Degrees(log.Celsius)}",
            $"Rezerwa: {log.Spare}% · Próg rezerwy: {log.SpareThreshold}%",
            $"Zużycie (Percentage Used): {log.Used}%",
            $"Odczyt: {Units(log.Read)}", $"Zapis: {Units(log.Written)}",
            $"Czas pracy: {log.Hours} h · Cykle zasilania: {log.Cycles}",
            $"Niebezpieczne wyłączenia: {log.UnsafeShutdowns}",
            $"Błędy nośnika i integralności danych: {log.MediaErrors}",
            $"Wpisy dziennika błędów: {log.ErrorEntries}");
    }

    private static string Units(DataUnits units)
    {
        // 1 TB = 1 953 125 units of 512 000 B. Divide before scaling to preserve the entire UInt128 range.
        const uint perTb = 1_953_125;
        var whole = units.Count / perTb;
        var hundredths = ((units.Count % perTb) * 100 + perTb / 2) / perTb;
        return $"{units.Count} jedn. ({whole + hundredths / 100},{hundredths % 100:00} TB)";
    }

    private string Degrees(HardwareReading<double> reading) => FormatReading(reading, v => $"{v:0.##} °C");

    internal string Temperatures(IReadOnlyList<ThermalZone> zones)
    {
        var lines = new List<string> { "Strefy termiczne ACPI — próbki co 2 s" };
        foreach (var zone in zones)
        {
            string source = zone.Source == ThermalReader.Perf ? "Liczniki Windows" : "WMI ACPI";
            var values = zone.Samples.Select(Degrees).ToArray();
            string series = values.Length == 3 && values.All(v => v == values[0])
                ? $"3 × {values[0]}" : string.Join(" / ", values);
            lines.Add($"{source} — {series}");
        }
        lines.Add("Rdzenie CPU i GPU — Niedostępne bez dodatkowych sterowników (D22)");
        return Lines([.. lines]);
    }
}
