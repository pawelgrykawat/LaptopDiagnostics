using System.Globalization;
using LaptopDiagnostics.Contracts;
using StorageFields = System.Collections.Generic.IReadOnlyDictionary<string, LaptopDiagnostics.Contracts.HardwareReading<ulong>>;

namespace LaptopDiagnostics.Agent.Core;

public interface IReliabilitySource
{
    Task<IReadOnlyList<CimRow>> ReadAssociatedAsync(uint disk, IReadOnlyList<string> fields, CancellationToken token);
    Task<IReadOnlyList<CimRow>> ReadDirectAsync(uint disk, IReadOnlyList<string> fields, CancellationToken token);
}

public sealed record DiskHealth(PhysicalDisk Disk, HardwareReading<NvmeLog>? Smart,
    HardwareReading<StorageFields> Storage);

public sealed class DiskHealthReader(INvmeSource native, IReliabilitySource reliability)
{
    private const string Storage = "MSFT_StorageReliabilityCounter";
    private static readonly string[] Fields = ["Temperature", "TemperatureMax", "Wear", "PowerOnHours",
        "StartStopCycleCount", "ReadErrorsTotal", "WriteErrorsTotal", "ReadErrorsUncorrected", "WriteErrorsUncorrected"];

    public async Task<DiskHealth> ReadAsync(PhysicalDisk disk, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (disk.Role != DiskRole.Internal || disk.BusType.Value == 7 ||
            !uint.TryParse(disk.DeviceId.Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
            return new(disk, null, HardwareReading<StorageFields>.NotAvailable(
                Storage, reason: NotAvailableReason.Excluded));

        HardwareReading<NvmeLog>? smart = null;
        if (disk.BusType.Value == 17)
        {
            try
            {
                smart = await Task.Run(() => NvmeLog.Parse(native.Read(id)), token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                smart = ReadingErrors.From<NvmeLog>(NvmeLog.Source, ex);
            }
        }

        token.ThrowIfCancellationRequested();
        try
        {
            var rows = await reliability.ReadAssociatedAsync(id, Fields, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Some providers silently hide the association without elevation. A direct query
            // can still report AccessDenied, or return a counter on older providers.
            if (rows.Count == 0)
            {
                rows = await reliability.ReadDirectAsync(id, Fields, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
            if (rows.Count != 1)
                return new(disk, smart, HardwareReading<StorageFields>.NotAvailable(Storage,
                    reason: rows.Count == 0 ? NotAvailableReason.NoInstance : NotAvailableReason.AmbiguousInstance));

            var fields = Fields.ToDictionary(field => field, field => rows[0].Counter(Storage, field));
            return new(disk, smart, fields.Values.All(field => field.UnavailableReason == NotAvailableReason.MissingValue)
                ? HardwareReading<StorageFields>.NotAvailable(Storage, reason: NotAvailableReason.EmptyCounters)
                : HardwareReading<StorageFields>.Ok(Storage, fields));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return new(disk, smart, ReadingErrors.From<StorageFields>(Storage, ex));
        }
    }
}
