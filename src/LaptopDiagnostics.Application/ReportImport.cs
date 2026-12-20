using System.Text.Json;
using LaptopDiagnostics.Domain;
using Contract = LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Application;

public enum ImportStatus { Imported, AlreadyImported, Conflict, Rejected }

public sealed record ImportResult(ImportStatus Status, MatchKind? Match = null, string? Reason = null)
{
    public static ImportResult Reject(string reason) => new(ImportStatus.Rejected, Reason: reason);
}

public sealed record RecentReport(DateTimeOffset CreatedAtUtc, string? Manufacturer, string? Model,
    AssignmentStatus Status, string? ImportedBy, Guid ReportId);

public interface IReportStore
{
    Task<ImportResult> SaveAsync(DiagnosticReport report, IReadOnlyList<IdentifierKey> keys, CancellationToken token);
    Task<IReadOnlyList<RecentReport>> RecentAsync(CancellationToken token);
}

public sealed class ReportImport(IReportStore store)
{
    public const int MaxBytes = Contract.AgentApi.MaxBytes;

    public async Task<ImportResult> ImportAsync(ReadOnlyMemory<byte> bytes, ImportChannel channel,
        CancellationToken token = default, Guid? importedBy = null)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.IsEmpty) return ImportResult.Reject("Plik jest pusty.");
        if (bytes.Length > MaxBytes) return ImportResult.Reject("Plik przekracza limit 5 MiB.");
        if (!Enum.IsDefined(channel)) return ImportResult.Reject("Nieznany kanał importu.");

        DiagnosticReport report;
        IReadOnlyList<IdentifierKey> keys;
        try
        {
            var original = bytes.ToArray();
            using var document = JsonDocument.Parse(original, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != JsonValueKind.String || version.GetString() != Contract.DiagnosticReport.CurrentSchema)
                return ImportResult.Reject("Nieobsługiwana wersja schematu. Wymagana wersja 1.0.");
            if (!root.TryGetProperty("reportId", out var id) || id.ValueKind != JsonValueKind.String
                || !id.TryGetGuid(out var guid) || guid == Guid.Empty)
                return ImportResult.Reject("Brak poprawnego identyfikatora reportId.");

            var data = ReportCanonicalization.Read(root);
            if (!Valid(data)) return ImportResult.Reject("Brak wymaganych sekcji lub nieprawidłowe dane raportu.");
            var inventory = data.Inventory;
            keys = DeviceMatching.Keys(Text(inventory.Identifiers.SmbiosUuid), Text(inventory.Device.Manufacturer),
                Text(inventory.Identifiers.SerialNumber));
            if (keys.Any(k => k.Manufacturer.Length > 256 || k.Value.Length > 256)
                || Text(inventory.Device.Manufacturer)?.Length > 256 || Text(inventory.Device.Model)?.Length > 256)
                return ImportResult.Reject("Producent, model lub identyfikator przekracza 256 znaków.");

            var source = root.GetProperty("inventory");
            report = new()
            {
                ReportId = data.ReportId, SchemaVersion = data.SchemaVersion, AgentVersion = data.Agent.Version,
                ImportedByUserId = importedBy,
                CreatedAtUtc = data.CreatedAtUtc.ToUniversalTime(), ImportedAtUtc = DateTimeOffset.UtcNow,
                Channel = channel, ContentHash = ReportCanonicalization.Hash(data),
                OriginalBytes = original, ContentJson = root.GetRawText(),
                Snapshot = Snapshot(inventory, source),
                Benchmarks = data.Benchmarks.Results.Select(Benchmark).ToList()
            };
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or OverflowException)
        {
            return ImportResult.Reject("Nieprawidłowy JSON lub dane niezgodne ze schematem 1.0.");
        }

        return await store.SaveAsync(report, keys, token);
    }

    private static bool Valid(Contract.DiagnosticReport data) =>
        data.CreatedAtUtc != default && !string.IsNullOrWhiteSpace(data.Agent.Version)
        && data.Inventory.Processors.Items.All(p => p is not null)
        && data.Inventory.Memory.Modules.Items.All(m => m is not null)
        && data.Inventory.Graphics.Items.All(g => g is not null)
        && data.Inventory.Disks.Disks.Items.All(d => d is not null)
        && data.Diagnostics.DiskHealth.All(d => d is not null)
        && Enum.IsDefined(data.Benchmarks.Status)
        && (data.Benchmarks.Status != Contract.BenchmarkRunStatus.NotRun || data.Benchmarks.Results.Count == 0)
        && data.Benchmarks.Results.All(b => b is not null && Enum.IsDefined(b.Status)
            && !string.IsNullOrWhiteSpace(b.MethodId) && !string.IsNullOrWhiteSpace(b.MethodVersion)
            && !string.IsNullOrWhiteSpace(b.Unit) && b.Trials.All(t => t is not null)
            && (b.RelativeSpread is not double spread || double.IsFinite(spread)));

    private static string? Text(Contract.HardwareReading<string> reading) =>
        reading.TryGetValue(out var value) ? value?.Trim() : null;

    private static HardwareSnapshot Snapshot(Contract.DeviceInventory inventory, JsonElement source)
    {
        var cpu = inventory.Processors.Items.FirstOrDefault();
        var ram = inventory.Memory;
        return new()
        {
            Manufacturer = Text(inventory.Device.Manufacturer), Model = Text(inventory.Device.Model),
            Family = Text(inventory.Device.SystemFamily),
            CpuName = cpu is null ? null : Text(cpu.Name),
            CpuCores = cpu != null && cpu.NumberOfCores.TryGetValue(out int cores) ? cores : null,
            CpuThreads = cpu != null && cpu.NumberOfLogicalProcessors.TryGetValue(out int threads) ? threads : null,
            RamBytes = ram.ModuleTotal.TryGetValue(out var total) ? total?.Bytes : null,
            RamModuleCount = ram.Modules.Problem == null && ram.Modules.ErrorMessage == null ? ram.Modules.Items.Count : null,
            GraphicsJson = source.GetProperty("graphics").GetProperty("items").GetRawText(),
            DisksJson = DeviceHistory.InternalDisksJson(source.GetProperty("disks").GetProperty("disks").GetProperty("items"))
        };
    }

    private static BenchmarkResult Benchmark(Contract.BenchmarkResult result) => new()
    {
        MethodId = result.MethodId, MethodVersion = result.MethodVersion, Unit = result.Unit,
        Median = result.Median, RelativeSpread = result.RelativeSpread, ValidTrials = result.ValidTrials,
        Status = result.Status.ToString(),
        OnAcPower = result.Context.Power.ACLineStatus switch { 0 => false, 1 => true, _ => null },
        PowerMode = result.Context.Power.EffectiveOverlayScheme
    };
}
