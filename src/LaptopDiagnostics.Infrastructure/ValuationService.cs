using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Infrastructure;

public sealed class ValuationService(AppDbContext db)
{
    public Task<ValuationModel?> Latest(bool demo, CancellationToken ct) =>
        db.Models.AsNoTracking().Where(m => m.Synthetic == demo).OrderByDescending(m => m.Id).FirstOrDefaultAsync(ct);

    public Task<ValuationRuleSet> Rules(CancellationToken ct) =>
        db.PricingRules.AsNoTracking().OrderByDescending(r => r.Id).FirstAsync(ct);

    public async Task<TrainingPoint[]> Data(bool demo, int days, DateOnly today, CancellationToken ct)
    {
        if (days is < 1 or > 3650) throw new PricingException("Zakres obserwacji musi wynosić od 1 do 3650 dni.");
        var start = today.AddDays(-days);
        var offers = await (from o in db.MarketObservations.AsNoTracking()
                            join b in db.MarketBatches on o.BatchId equals b.Id
                            where o.IsSynthetic == demo && (b.Channel == MarketChannel.Synthetic) == demo && b.WithdrawnUtc == null
                                && o.Currency == "PLN" && o.Market == "PL" && o.PriceKind == "RetailAsking" && o.Price > 0
                                && o.Observed >= start && o.Observed <= today
                            orderby o.Observed descending, b.CreatedUtc descending, o.Id descending
                            select o).ToListAsync(ct);
        List<TrainingPoint> rows = [];
        foreach (var o in offers.DistinctBy(o => o.OfferKey))
        {
            ct.ThrowIfCancellationRequested();
            if (o.Excluded || o.Features.Exclusions.Length > 0 ||
                o.Features.Condition is not ("A" or "B" or "C" or "używany")) continue;
            var f = PricingFeatures.Offer(o);
            if (PricingFeatures.Vector(f, today.Year) is { } x)
                rows.Add(new(o.Id.ToString(), o.Observed, o.Source, o.Title, o.Price, f, x));
        }
        if (!demo)
        {
            var since = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var history = await (from d in db.Decisions.AsNoTracking()
                                 join v in db.Valuations on d.ValuationId equals v.Id
                                 join m in db.Models on v.ModelId equals m.Id
                                 join r in db.Reports on v.ReportId equals r.ReportId
                                 where !m.Synthetic && d.CreatedUtc >= since
                                 orderby d.Id descending
                                 select new { d.Id, d.CreatedUtc, d.Price, d.Reason, v.Result, Device = r.DeviceId ?? r.ReportId }).ToListAsync(ct);
            foreach (var d in history.DistinctBy(h => h.Device))
            {
                if (d.Reason == null || d.Price <= 0 || d.Price == d.Result.Price) continue;
                var f = d.Result.Features;
                if (PricingFeatures.Vector(f, today.Year) is { } x)
                    rows.Add(new($"decision-{d.Id}", DateOnly.FromDateTime(d.CreatedUtc.UtcDateTime),
                        "Wycena skorygowana", $"{f.Brand} {f.Family} {f.CpuLine}", d.Price, f, x, true));
            }
        }
        return rows.OrderBy(r => r.Key, StringComparer.Ordinal).ToArray();
    }

    public async Task<ValuationModel> Train(bool demo, int days, Guid? actor, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var rows = await Data(demo, days, DateOnly.FromDateTime(now.UtcDateTime), ct);
        var snapshot = Hedonic.Train(rows, days, now.Year, ct);
        var model = new ValuationModel(demo, now, actor, rows.Min(p => p.Date), rows.Max(p => p.Date),
            rows.Length - snapshot.Outliers.Length, snapshot);
        db.Models.Add(model);
        db.Record(actor, "TrainModel", null, demo ? "Synthetic" : "Real");
        await db.SaveChangesAsync(ct);
        return model;
    }

    public async Task SaveRules(ValuationRuleSet rules, CancellationToken ct)
    {
        if (rules.Visual is not { } rates || rates.Minor < 0 || rates.Visible < rates.Minor || rates.Severe < rates.Visible ||
           rates.Severe > 100 || rates.Limit is < 0 or > 100 ||
           new[] { rates.Screen, rates.Hinge, rates.Charger }.Any(p => p < 0 || p > 100000 || Math.Round(p, 2) != p))
            throw new PricingException("Sprawdź rosnące potrącenia i limit (0–100%) oraz koszty (0–100 000 zł).");
        if (rules.PartsFactor is <= 0 or > 1 ||
            new[] { rules.Battery, rules.SmallDrive, rules.LargeDrive }.Any(cost => cost < 0 || cost > 100000 || Math.Round(cost, 2) != cost))
            throw new PricingException("Sprawdź koszty (0–100 000 zł) oraz mnożnik (powyżej 0 do 1).");
        db.PricingRules.Add(rules);
        db.Record(rules.AuthorId, "ValuationRules", null);
        await db.SaveChangesAsync(ct);
    }

    public async Task<Valuation> Quote(Guid reportId, Guid? actor, CancellationToken ct)
    {
        var model = await Latest(false, ct) ?? throw new PricingException("Brak rzeczywistego modelu. Administrator musi go przeliczyć na minimum 50 obserwacjach.");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var current = await Data(false, model.Snapshot.WindowDays, today, ct);
        var active = current.Select(p => p.Key).ToHashSet();
        if (current.Length < Hedonic.Minimum || model.Snapshot.Sample.Any(p => !p.Correction && !active.Contains(p.Key)))
            throw new PricingException("Dane modelu wygasły, zostały wycofane lub zastąpione. Przelicz model na minimum 50 obserwacjach.");
        var assessment = await db.Assessments.AsNoTracking().Where(a => a.ReportId == reportId)
            .OrderByDescending(a => a.AssessedAtUtc).ThenByDescending(a => a.Id).FirstOrDefaultAsync(ct)
            ?? throw new PricingException("Brak oceny technicznej badania.");
        var json = await db.Reports.Where(r => r.ReportId == reportId).Select(r => r.ContentJson).SingleAsync(ct);
        var report = DeviceHistory.Read(json);
        var rules = await Rules(ct);
        var capacities = AssessmentMapping.Drives(report).Where(AssessmentMapping.Internal).Select(PricingFeatures.Capacity).ToArray();
        var visual = await db.Inspections.AsNoTracking().Where(v => v.ReportId == reportId)
            .OrderByDescending(v => v.Version).FirstOrDefaultAsync(ct);
        if (visual?.Version != assessment.Details.VisualVersion)
            throw new PricingException("Ocena nie uwzględnia ostatnich oględzin. Odśwież badanie.");
        var result = ValuationCalculator.Calculate(model.Snapshot, report.Inventory, capacities, assessment, rules, visual);
        var proposal = new Valuation(reportId, assessment.Id, model.Id, rules.Id, DateTimeOffset.UtcNow, actor, result);
        db.Valuations.Add(proposal);
        db.Record(actor, "ValueReport", reportId);
        await db.SaveChangesAsync(ct);
        return proposal;
    }

    public async Task Decide(Guid reportId, long proposalId, Guid actor, decimal? corrected, string? reason, CancellationToken ct)
    {
        var v = await db.Valuations.AsNoTracking().Where(v => v.ReportId == reportId).OrderByDescending(v => v.Id).FirstOrDefaultAsync(ct);
        if (v == null || v.Id != proposalId) throw new PricingException("Odśwież badanie i wybierz aktualną propozycję.");
        if (corrected.HasValue && (corrected < 0 || corrected > 999999999999m || decimal.Round(corrected.Value, 2) != corrected ||
            corrected == v.Result.Price || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500))
            throw new PricingException("Podaj inną, nieujemną cenę z dokładnością do grosza i uzasadnienie do 500 znaków.");
        db.Decisions.Add(new(proposalId, actor, DateTimeOffset.UtcNow, corrected ?? v.Result.Price, corrected.HasValue ? reason!.Trim() : null));
        db.Record(actor, corrected.HasValue ? "CorrectValuation" : "ApproveValuation", reportId, $"Success | {proposalId}");
        await db.SaveChangesAsync(ct);
    }
}
