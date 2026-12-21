using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Infrastructure;

public sealed record MarketSummary(string Source, int Independent, int Excluded, DateOnly First, DateOnly Last);

public sealed class MarketService(AppDbContext db)
{
    private IQueryable<MarketObservation> Active(bool synthetic) =>
        from o in db.MarketObservations.AsNoTracking()
        join b in db.MarketBatches on o.BatchId equals b.Id
        where b.WithdrawnUtc == null && o.IsSynthetic == synthetic
        select o;

    public async Task<MarketImportBatch> ImportAsync(MarketPreview preview, int[] selected, Guid? actor, CancellationToken ct)
    {
        bool demo = preview.Channel == MarketChannel.Synthetic;
        if (demo != (actor == null) || preview.Rows.Any(o => o.IsSynthetic != demo))
            throw new InvalidOperationException("Nieprawidłowy kanał.");
        var picked = selected.Distinct().Order().ToArray();
        if (picked.Length == 0 || picked.Any(i => i < 0 || i >= preview.Rows.Count))
            throw new FormatException("Zaznacz oferty z bieżącego podglądu.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Serialize the rolling-window check with concurrent imports and withdrawals.
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE laptopdiagnostics.market_import_batches IN SHARE ROW EXCLUSIVE MODE", ct);
        var keys = picked.Select(i => preview.Rows[i].Fingerprint).ToArray();
        var dates = await Active(demo).Where(o => keys.Contains(o.Fingerprint))
            .Select(o => new { o.Fingerprint, o.Observed }).ToListAsync(ct);
        var batch = new MarketImportBatch
        {
            UserId = actor,
            Source = preview.Source,
            Channel = preview.Channel,
            ParserVersion = MarketParser.Version,
            Recognized = preview.Rows.Count,
            Rejected = preview.Errors.Count
        };
        foreach (int i in picked)
        {
            var o = preview.Rows[i];
            if (dates.Any(d => MarketParser.Duplicate(o, d.Fingerprint, d.Observed))) continue;
            dates.Add(new { o.Fingerprint, o.Observed });
            batch.Observations.Add(o);
        }
        batch.Skipped = batch.Recognized - batch.Observations.Count;
        db.MarketBatches.Add(batch);
        db.Record(actor, "MarketImport", batch.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch;
    }

    public async Task<bool> WithdrawAsync(Guid batchId, Guid actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.MarketBatches.Where(b => b.Id == batchId && b.WithdrawnUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.WithdrawnUtc, DateTimeOffset.UtcNow), ct);
        if (changed == 0) return false;
        db.Record(actor, "MarketWithdraw", batchId);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public Task<List<MarketSummary>> SummaryAsync(bool demo, CancellationToken ct) =>
        Active(demo).GroupBy(o => o.Source).Select(g => new MarketSummary(g.Key,
            g.Where(o => !o.Excluded).Select(o => o.OfferKey).Distinct().Count(),
            g.Count(o => o.Excluded), g.Min(o => o.Observed), g.Max(o => o.Observed))).ToListAsync(ct);
}
