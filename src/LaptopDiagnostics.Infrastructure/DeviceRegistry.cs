using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Infrastructure;

public sealed record DeviceRow(Guid Id, IdentificationStatus Status, string? Manufacturer, string? Model,
    string? Family, int Count, DateTimeOffset? Last, bool HasIdentifiers, bool IsReport, TechnicalGrade? Grade,
    decimal? ApprovedPrice, bool Inspected);

public sealed class DeviceRegistry(AppDbContext db)
{
    public const int PageSize = 20;
    public async Task<List<DeviceRow>> SearchAsync(string? query, IdentificationStatus? status,
        DateOnly? from, DateOnly? to, bool oldest, int page, CancellationToken ct, bool includeUnassigned = false)
    {
        var devices = db.Devices.AsNoTracking();
        if (status.HasValue) devices = devices.Where(d => d.Status == status);
        if (!string.IsNullOrWhiteSpace(query))
        {
            string term = query.Trim().ToUpperInvariant();
            string uuid = Guid.TryParse(term, out var id) ? id.ToString("D").ToUpperInvariant() : term;
            devices = devices.Where(d => d.Identifiers.Any(i =>
                i.Kind == IdentifierKind.SerialNumber && i.Value == term ||
                i.Kind == IdentifierKind.SmbiosUuid && i.Value == uuid)
                || db.Reports.Any(r => r.DeviceId == d.Id &&
                    (r.Snapshot.Manufacturer!.ToUpper() == term || r.Snapshot.Model!.ToUpper() == term)));
        }
        var rows = from device in devices
                   from last in db.Reports.Where(r => r.DeviceId == device.Id)
                       .OrderByDescending(r => r.CreatedAtUtc).ThenByDescending(r => r.ReportId)
                       .Take(1).DefaultIfEmpty()
                   select new
                   {
                       device.Id,
                       Pending = device.Status == IdentificationStatus.PendingReview,
                       last.Snapshot.Manufacturer,
                       last.Snapshot.Model,
                       last.Snapshot.Family,
                       Last = (DateTimeOffset?)last.CreatedAtUtc,
                       Count = db.Reports.Count(r => r.DeviceId == device.Id),
                       HasIdentifiers = device.Identifiers.Any(),
                       Grade = db.Assessments.Where(a => a.ReportId == last.ReportId)
                           .OrderByDescending(a => a.AssessedAtUtc).ThenByDescending(a => a.Id)
                           .Select(a => (TechnicalGrade?)a.Grade).FirstOrDefault(),
                       LastReport = (Guid?)last.ReportId,
                       IsReport = false
                   };
        if (includeUnassigned && status != IdentificationStatus.Confirmed)
        {
            var pending = db.Reports.Where(r => r.Status == AssignmentStatus.PendingIdentification && r.DeviceId == null);
            if (!string.IsNullOrWhiteSpace(query))
            {
                string term = query.Trim().ToUpperInvariant();
                pending = pending.Where(r => r.Snapshot.Manufacturer!.ToUpper() == term || r.Snapshot.Model!.ToUpper() == term);
            }
            rows = rows.Concat(pending.Select(r => new
            {
                Id = r.ReportId,
                Pending = true,
                r.Snapshot.Manufacturer,
                r.Snapshot.Model,
                r.Snapshot.Family,
                Last = (DateTimeOffset?)r.CreatedAtUtc,
                Count = 1,
                HasIdentifiers = false,
                Grade = db.Assessments.Where(a => a.ReportId == r.ReportId)
                    .OrderByDescending(a => a.AssessedAtUtc).ThenByDescending(a => a.Id)
                    .Select(a => (TechnicalGrade?)a.Grade).FirstOrDefault(),
                LastReport = (Guid?)r.ReportId,
                IsReport = true
            }));
        }
        if (from is DateOnly start)
        {
            var min = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            rows = rows.Where(r => r.Last >= min);
        }
        if (to is DateOnly end)
        {
            var max = new DateTimeOffset(end.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
            rows = rows.Where(r => r.Last <= max);
        }
        var prioritized = rows.OrderByDescending(r => r.IsReport);
        var ordered = oldest ? prioritized.ThenBy(r => r.Last) : prioritized.ThenByDescending(r => r.Last);
        return await ordered.ThenBy(r => r.Id).Skip((Math.Clamp(page, 1, 10000000) - 1) * PageSize)
            .Take(PageSize + 1).Select(r => new DeviceRow(r.Id,
                r.Pending ? IdentificationStatus.PendingReview : IdentificationStatus.Confirmed, r.Manufacturer, r.Model,
                r.Family, r.Count, r.Last, r.HasIdentifiers, r.IsReport, r.Grade,
                (from decision in db.Decisions
                 join price in db.Valuations on decision.ValuationId equals price.Id
                 join report in db.Reports on price.ReportId equals report.ReportId
                 where report.DeviceId == r.Id
                 orderby decision.Id descending
                 select (decimal?)decision.Price).FirstOrDefault(), HasInspection(db.Inspections.Where(v => v.ReportId == r.LastReport)
                    .OrderByDescending(v => v.Version).FirstOrDefault()))).ToListAsync(ct);
    }

    private static bool HasInspection(VisualAssessment? entry) => entry?.Assessed == true;

    public async Task<byte[]?> DownloadAsync(Guid id, Guid actor, CancellationToken ct)
    {
        var bytes = await db.Reports.Where(r => r.ReportId == id).Select(r => r.OriginalBytes).SingleOrDefaultAsync(ct);
        if (bytes == null) return null;
        db.Record(actor, "DownloadReport", id);
        await db.SaveChangesAsync(ct);
        return bytes;
    }

    public async Task<bool> DecideAsync(Guid reportId, Guid? target, Guid actor, string? reason, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // A second submit waits here and sees the committed assignment.
        var report = await db.Reports.FromSqlInterpolated(
            $"SELECT * FROM laptopdiagnostics.diagnostic_reports WHERE report_id = {reportId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (report == null || !DeviceHistory.CanAssign(report.Status, report.DeviceId, reason)) return false;
        Device device;
        if (target is Guid existing)
        {
            var found = await db.Devices.Include(d => d.Identifiers).SingleOrDefaultAsync(d => d.Id == existing, ct);
            if (found == null) return false;
            device = found;
            if (device.Status == IdentificationStatus.PendingReview)
                await db.Devices.Where(d => d.Id == existing)
                    .ExecuteUpdateAsync(set => set.SetProperty(d => d.Status, IdentificationStatus.Confirmed), ct);
        }
        else
        {
            device = new Device { Status = IdentificationStatus.Confirmed };
            db.Devices.Add(device);
        }

        // Never transfer a key or replace a conflicting identifier on a manual decision.
        foreach (var key in DeviceHistory.Keys(DeviceHistory.Read(report.ContentJson).Inventory))
        {
            var known = device.Identifiers.FirstOrDefault(i => DeviceMatching.Same(i, key));
            if (known != null) known.Observe(report.CreatedAtUtc);
            else if (!device.Identifiers.Any(i => i.Kind == key.Kind) &&
                !await db.Identifiers.AnyAsync(i => i.Kind == key.Kind && i.Value == key.Value &&
                    i.Manufacturer == key.Manufacturer, ct))
            {
                var identifier = new DeviceIdentifier
                {
                    DeviceId = device.Id,
                    Kind = key.Kind,
                    Manufacturer = key.Manufacturer,
                    Value = key.Value
                };
                identifier.Observe(report.CreatedAtUtc);
                device.Identifiers.Add(identifier);
            }
        }
        report.DeviceId = device.Id;
        report.Status = AssignmentStatus.Assigned;
        var cpu = await db.Snapshots.Where(s => s.ReportId == reportId).Select(s => s.CpuName).SingleAsync(ct);
        await new AssessmentService(db).AppendAsync(device.Id, cpu, report.ContentJson, ct);
        db.Record(actor, target.HasValue ? "AssignReport" : "ConfirmNewDevice", reportId,
            $"Success | {device.Id} | {reason!.Trim()}");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            return false;
        }
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<bool> ConfirmAsync(Guid id, Guid actor, string? reason, CancellationToken ct)
    {
        if (!DeviceHistory.ValidReason(reason)) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.Devices.Where(d => d.Id == id && d.Status == IdentificationStatus.PendingReview)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.Status, IdentificationStatus.Confirmed), ct);
        if (changed != 1) return false;
        db.Record(actor, "ConfirmDevice", id, $"Success | {reason!.Trim()}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
