using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent;

internal sealed partial class ReportFormatter
{
    internal bool HasDenial { get; private set; }

    private static string QualityLabel(QualityReason reason) => reason switch
    {
        QualityReason.OutOfRange => "poza zakresem",
        QualityReason.ConstantOverSamples => "stała w trzech próbkach",
        _ => "stała i poza zakresem"
    };

    internal string FormatProcessors(InventorySection<ProcessorDetails> section)
    {
        if (section.Problem is { } problem)
            return FormatReading(problem, _ => "");

        var lines = new List<string> { $"Liczba wykrytych procesorów: {section.Items.Count}" };
        foreach (var (processor, index) in section.Items.Select((item, index) => (item, index + 1)))
        {
            lines.Add(Lines(
                "", $"Procesor {index}", $"Nazwa: {Format(processor.Name)}",
                $"Producent: {Format(processor.Manufacturer)}", $"Rdzenie: {FormatNumber(processor.NumberOfCores)}",
                $"Procesory logiczne: {FormatNumber(processor.NumberOfLogicalProcessors)}",
                $"Maksymalne taktowanie: {FormatNumber(processor.MaxClockSpeed, " MHz")}"));
        }

        return Lines([.. lines]);
    }

    internal string FormatMemory(MemoryDetails memory)
    {
        string total = FormatCapacity(memory.ModuleTotal);
        if (memory.ModuleTotal.Status == ReadingStatus.NotAvailable)
        {
            total += memory.PartialModuleTotal is { } partial
                ? $" (suma częściowa: {GiB(partial)})"
                : " (suma częściowa niedostępna)";
        }

        var lines = new List<string>
        {
            $"Pamięć widoczna dla systemu: {FormatCapacity(memory.SystemVisible)}",
            $"Suma pojemności modułów: {total}"
        };
        if (memory.Modules.Problem is { } problem)
            lines.Add(FormatReading(problem, _ => ""));
        else if (memory.Modules.Items.Count == 0)
            lines.Add("Brak danych o modułach");

        foreach (var (module, index) in memory.Modules.Items.Select((item, index) => (item, index + 1)))
        {
            lines.Add(Lines(
                "", $"Moduł {index}", $"Gniazdo: {Format(module.DeviceLocator)}",
                $"Bank: {Format(module.BankLabel)}", $"Pojemność: {FormatCapacity(module.Capacity)}",
                $"Szybkość skonfigurowana: {FormatNumber(module.ConfiguredClockSpeed, " MHz")}",
                $"Szybkość: {FormatNumber(module.Speed, " MHz")}", $"Producent: {Format(module.Manufacturer)}",
                $"Numer części: {Format(module.PartNumber)}", $"Typ SMBIOS: {FormatReading(module.SMBIOSMemoryType, HardwareLabels.MemoryType)}"));
        }

        return Lines([.. lines]);
    }

    internal string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

    internal string FormatGraphics(InventorySection<GraphicsAdapter> section) =>
        FormatSection(section, "Brak danych o kartach graficznych", (adapter, index) => Lines(
            $"Karta {index}", $"Nazwa: {Format(adapter.Name)}",
            $"Producent / zgodność: {Format(adapter.AdapterCompatibility)}",
            $"Sterownik: {Format(adapter.DriverVersion)}", $"Układ: {Format(adapter.VideoProcessor)}",
            $"Rodzaj: {HardwareLabels.GraphicsKind(adapter.Kind)}"));

    internal string FormatDisks(DiskInventory inventory) => Lines(
        $"Nośnik agenta: {HardwareLabels.AgentDisk(inventory.AgentDisk)}",
        "Stan zgłaszany przez Windows to informacja systemu, nie diagnoza SMART.",
        FormatSection(inventory.Disks, "Brak danych o dyskach", (disk, index) => Lines(
            $"Dysk {index}", $"Nazwa: {Format(disk.FriendlyName)}", $"Model: {Format(disk.Model)}",
            $"Pojemność: {FormatReading(disk.Size, capacity => $"{capacity.Bytes / 1_000_000_000m:0.##} GB / {GiB(capacity)}")}",
            $"Typ nośnika: {FormatReading(disk.MediaType, HardwareLabels.DiskMedia)}",
            $"Magistrala: {FormatReading(disk.BusType, HardwareLabels.DiskBus)}",
            $"Rola: {HardwareLabels.DiskRoleLabel(disk.Role)}",
            $"Stan Windows: {FormatReading(disk.HealthStatus, HardwareLabels.DiskHealth)}")));

    internal string FormatSection<T>(InventorySection<T> section, string empty, Func<T, int, string> format)
    {
        if (section.Problem is { } problem)
            return FormatReading(problem, _ => "");

        return section.Items.Count == 0 ? empty :
            string.Join(Environment.NewLine + Environment.NewLine, section.Items.Select((item, index) => format(item, index + 1)));
    }

    internal string GiB(MemoryCapacity capacity) => $"{capacity.Bytes / 1_073_741_824m:0.##} GiB";

    internal string FormatCapacity(HardwareReading<MemoryCapacity> reading) =>
        FormatReading(reading, GiB);

    internal string Format(HardwareReading<string> reading) => FormatReading(reading, value => value);

    internal string FormatNumber(HardwareReading<int> reading, string suffix = "") =>
        FormatReading(reading, value => $"{value}{suffix}");

    internal string FormatReading<T>(HardwareReading<T> reading, Func<T, string> format) where T : notnull
    {
        if (reading.TryGetValue(out var value))
            return format(value) + (reading.Quality == ReadingQuality.Suspect
                ? " ⚠ Wartość wymaga weryfikacji (" + QualityLabel(reading.QualityReason) + ")" : "");

        if (reading.Status == ReadingStatus.AccessDenied) HasDenial = true;

        return reading.Status switch
        {
            ReadingStatus.AccessDenied => "🔒 Wymaga uprawnień administratora",
            ReadingStatus.NotAvailable when reading.UnavailableReason == NotAvailableReason.CyclesNotReported =>
                "Brak danych (bateria nie raportuje cykli)",
            ReadingStatus.NotAvailable when reading.UnavailableReason == NotAvailableReason.SourceNotSupported =>
                "Źródło nieobsługiwane",
            ReadingStatus.Failed when reading.FailureReason == ReadingFailureReason.MissingInstance =>
                "Błąd odczytu: brak instancji klasy.",
            ReadingStatus.Failed => $"Błąd odczytu: {reading.ErrorMessage}",
            ReadingStatus.NotAvailable when !string.IsNullOrWhiteSpace(reading.RawValue) =>
                $"Brak danych (surowa wartość: \"{reading.RawValue}\")",
            _ => "Brak danych"
        };
    }
}
