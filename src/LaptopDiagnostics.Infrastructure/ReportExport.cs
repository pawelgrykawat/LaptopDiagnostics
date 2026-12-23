using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace LaptopDiagnostics.Infrastructure;

public sealed record PdfFile(string Name, byte[] Bytes);
public sealed record PdfInput(Contracts.DiagnosticReport Report, DateTimeOffset Generated, string Importer,
    TechnicalAssessment? Assessment, VisualAssessment? Inspection, Valuation? Quote,
    ValuationDecision[] Decisions, Dictionary<Guid, string> Names, string? Model, string? Rules, string? MarketDates)
{
    public string Author(Guid? id) => id.HasValue ? Names.GetValueOrDefault(id.Value, "Brak danych") : "System";
    public string Code => Report.ReportId.ToString("N")[..8];
    public string FileName
    {
        get
        {
            var device = Report.Inventory.Device;
            var slug = Regex.Replace($"{device.Manufacturer.Value}-{device.Model.Value}", @"[^\p{L}\p{Nd}]+", "-").Trim('-');
            if (slug.Length == 0) slug = "urzadzenie";
            return $"LD_{Report.CreatedAtUtc.UtcDateTime:yyyy-MM-dd}_{slug[..Math.Min(80, slug.Length)]}_{Code}.pdf";
        }
    }
}

public sealed class ReportExport(AppDbContext db)
{
    public async Task<PdfFile?> GenerateAsync(Guid id, Guid? actor, CancellationToken ct)
    {
        var input = await LoadAsync(id, ct);
        if (input == null) return null;
        ct.ThrowIfCancellationRequested();
        var bytes = StudyPdf.Render(input);
        db.Record(actor, "DownloadPdf", id);
        await db.SaveChangesAsync(ct);
        return new(input.FileName, bytes);
    }

    private async Task<PdfInput?> LoadAsync(Guid id, CancellationToken ct)
    {
        // Read a single snapshot even if someone saves another inspection or decision.
        await using var tx = db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct) : null;
        var row = await db.Reports.Where(r => r.ReportId == id)
            .Select(r => new { r.ContentJson, r.ImportedByUserId }).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var assessment = await db.Assessments.AsNoTracking().Where(a => a.ReportId == id)
            .OrderByDescending(a => a.AssessedAtUtc).ThenByDescending(a => a.Id).FirstOrDefaultAsync(ct);
        var visual = await db.Inspections.AsNoTracking().Where(i => i.ReportId == id)
            .OrderByDescending(i => i.Version).FirstOrDefaultAsync(ct);
        var decisions = await (from d in db.Decisions.AsNoTracking()
                               join v in db.Valuations on d.ValuationId equals v.Id
                               where v.ReportId == id
                               orderby d.Id descending
                               select d).ToArrayAsync(ct);
        var quotes = db.Valuations.AsNoTracking().Where(v => v.ReportId == id);
        if (decisions.Length > 0) quotes = quotes.Where(v => v.Id == decisions[0].ValuationId);
        var quote = await quotes.OrderByDescending(v => v.Id).FirstOrDefaultAsync(ct);
        var history = decisions.Where(d => d.ValuationId == quote?.Id).Reverse().ToArray();
        var authors = history.Select(d => (Guid?)d.AuthorId).Append(row.ImportedByUserId).Append(visual?.AuthorId).ToArray();
        var names = await db.Users.Where(u => authors.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        string? model = null, rules = null, dates = null;
        if (quote != null)
        {
            var m = await db.Models.Where(m => m.Id == quote.ModelId).Select(m => new { m.Version, m.First, m.Last }).SingleAsync(ct);
            model = $"{m.Version} nr {quote.ModelId}";
            dates = $"{m.First:dd.MM.yyyy} – {m.Last:dd.MM.yyyy}";
            rules = await db.PricingRules.Where(r => r.Id == quote.RulesId).Select(r => r.Version).SingleAsync(ct);
        }
        if (tx != null) await tx.CommitAsync(ct);
        return new(DeviceHistory.Read(row.ContentJson), DateTimeOffset.UtcNow,
            row.ImportedByUserId is Guid user ? names.GetValueOrDefault(user, "Brak danych") : "Brak danych",
            assessment, visual, quote, history, names, model, rules, dates);
    }
}
