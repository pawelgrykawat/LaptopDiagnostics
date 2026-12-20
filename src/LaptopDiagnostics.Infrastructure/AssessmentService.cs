using System.Data;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Infrastructure;

public sealed class AssessmentService(AppDbContext db)
{
    private async Task<CpuReference> ReferenceAsync(CancellationToken ct)
    {
        var query = from report in db.Reports
                    join device in db.Devices on report.DeviceId equals device.Id
                    where device.Status == IdentificationStatus.Confirmed && report.Snapshot.CpuName != null
                    from test in report.Benchmarks
                    where (test.MethodId == "CPU-ST" || test.MethodId == "CPU-MT") &&
                        test.Status == "Completed" && test.OnAcPower == true && test.Median.HasValue
                    select new ReferencePoint(device.Id, report.Snapshot.CpuName!, test.MethodId,
                        test.MethodVersion, test.Unit, test.Median!.Value, test.OnAcPower == true, test.Status == "Completed");
        return new CpuReference(await query.ToListAsync(ct));
    }

    internal async Task AppendAsync(Guid? device, string? cpu, string json, CancellationToken ct)
    {
        var reference = await ReferenceAsync(ct);
        db.Assessments.Add(AssessmentMapping.Assess(device, cpu, json, reference, DateTimeOffset.UtcNow));
    }

    public async Task<int> RecalculateAsync(bool missingOnly, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var reference = await ReferenceAsync(ct);
        var query = db.Reports.AsNoTracking();
        if (missingOnly) query = query.Where(r => !db.Assessments.Any(a => a.ReportId == r.ReportId));
        int count = 0;
        var at = DateTimeOffset.UtcNow;
        // Hold one consistent peer population while loading the report bodies in bounded batches.
        var ids = await query.OrderBy(r => r.ReportId).Select(r => r.ReportId).ToArrayAsync(ct);
        foreach (var batch in ids.Chunk(20))
        {
            var rows = await db.Reports.Where(r => batch.Contains(r.ReportId))
                .Select(r => new { r.DeviceId, r.Snapshot.CpuName, r.ContentJson }).ToListAsync(ct);
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                db.Assessments.Add(AssessmentMapping.Assess(r.DeviceId, r.CpuName, r.ContentJson, reference, at));
                count++;
            }
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return count;
    }
}
