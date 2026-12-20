using System.Data;
using System.Data.Common;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace LaptopDiagnostics.Infrastructure;

internal sealed class ReportStore(AppDbContext db, ILogger<ReportStore> logger, AssessmentService assessments) : IReportStore
{
    public async Task<IReadOnlyList<RecentReport>> RecentAsync(CancellationToken token) =>
        await db.Reports.AsNoTracking().OrderByDescending(r => r.ImportedAtUtc).Take(20)
            .Select(r => new RecentReport(r.CreatedAtUtc, r.Snapshot.Manufacturer, r.Snapshot.Model, r.Status,
                db.Users.Where(u => u.Id == r.ImportedByUserId).Select(u => u.DisplayName).FirstOrDefault(), r.ReportId))
            .ToListAsync(token);

    public async Task<ImportResult> SaveAsync(DiagnosticReport report, IReadOnlyList<IdentifierKey> keys,
        CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await SaveOnceAsync(report, keys, token);
            }
            catch (Exception ex) when (ex is DbUpdateException or DbException or InvalidOperationException or TimeoutException)
            {
                // SaveOnceAsync has disposed the failed transaction. Reload both report and identifiers.
                db.ChangeTracker.Clear();
                var state = (ex.GetBaseException() as PostgresException)?.SqlState;
                if (attempt < 5 && state is (PostgresErrorCodes.UniqueViolation
                    or PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(20 * attempt), token);
                    continue;
                }

                logger.LogWarning("Import report failed ({Type}, SQLSTATE {State})", ex.GetType().Name, state);
                return ImportResult.Reject("Nie udało się potwierdzić zapisu raportu. Sprawdź stan bazy i ponów import.");
            }
        }
    }

    private async Task<ImportResult> SaveOnceAsync(DiagnosticReport report, IReadOnlyList<IdentifierKey> keys,
        CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var original = await db.Reports.AsNoTracking().Where(r => r.ReportId == report.ReportId)
            .Select(r => new { r.ContentHash, r.Status }).SingleOrDefaultAsync(token);
        if (original != null)
        {
            bool same = original.ContentHash.AsSpan().SequenceEqual(report.ContentHash);
            db.Record(report.ImportedByUserId, "Import", report.ReportId, same ? "AlreadyImported" : "Conflict");
            if (!same)
            {
                db.Conflicts.Add(new()
                {
                    ReportId = report.ReportId, ReceivedHash = report.ContentHash,
                    OriginalBytes = report.OriginalBytes, ReceivedAtUtc = report.ImportedAtUtc, Channel = report.Channel
                });
            }
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new(same ? ImportStatus.AlreadyImported : ImportStatus.Conflict,
                original.Status == AssignmentStatus.Assigned ? MatchKind.Existing : MatchKind.PendingReview);
        }

        var candidates = new List<Device>();
        foreach (var key in keys)
        {
            var owner = await db.Devices.Include(d => d.Identifiers).SingleOrDefaultAsync(d =>
                d.Identifiers.Any(id => id.Kind == key.Kind && id.Manufacturer == key.Manufacturer
                    && id.Value == key.Value), token);
            if (owner != null && !candidates.Contains(owner)) candidates.Add(owner);
        }

        var match = DeviceMatching.Decide(keys, candidates);
        report.Status = AssignmentStatus.PendingIdentification;
        report.DeviceId = null;
        if (match.Kind != MatchKind.PendingReview)
        {
            var device = match.Device ?? new Device { Status = IdentificationStatus.Confirmed };
            if (match.Kind == MatchKind.New) db.Devices.Add(device);
            foreach (var key in keys)
            {
                var identifier = device.Identifiers.SingleOrDefault(id => DeviceMatching.Same(id, key));
                if (identifier == null)
                {
                    identifier = new()
                    {
                        DeviceId = device.Id, Kind = key.Kind, Manufacturer = key.Manufacturer, Value = key.Value
                    };
                    db.Identifiers.Add(identifier);
                }
                identifier.Observe(report.CreatedAtUtc);
            }

            report.Status = AssignmentStatus.Assigned;
            report.DeviceId = device.Id;
            await db.SaveChangesAsync(token);
        }

        db.Reports.Add(report);
        await assessments.AppendAsync(report.DeviceId, report.Snapshot.CpuName, report.ContentJson, token);
        db.Record(report.ImportedByUserId, "Import", report.ReportId, "Imported");
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(ImportStatus.Imported, match.Kind);
    }
}
