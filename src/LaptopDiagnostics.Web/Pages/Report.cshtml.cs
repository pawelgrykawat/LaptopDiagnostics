using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Web.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReportModel(AppDbContext db, DeviceRegistry registry, ValuationService pricing, AssessmentService assessments) : PageModel
{
    public Contracts.DiagnosticReport Data { get; private set; } = null!;
    public Guid? DeviceId { get; private set; }
    public List<TechnicalAssessment> Assessments { get; private set; } = [];

    public List<VisualAssessment> Inspections { get; private set; } = [];
    public sealed class ItemInput
    {
        public Damage? Rating { get; set; }
        public string? Comment { get; set; }
    }

    public async Task<IActionResult> OnPostInspectAsync(Guid id, int? previous, ItemInput[] items, string? notes,
        bool swollen, bool cracked, bool brokenHinge, bool missingCharger, CancellationToken ct)
    {
        if (previous is null or < 0 or int.MaxValue || items.Length != 8 || notes?.Length > 2000 ||
            items.Any(i => i.Rating == null || !Enum.IsDefined(i.Rating.Value) || i.Comment?.Length > 500) ||
            !ModelState.IsValid)
            return BadRequest("Sprawdź osiem ocen, komentarze (do 500 znaków) i uwagi (do 2000 znaków).");
        var visual = new VisualAssessment(id, previous.Value + 1, Actor, DateTimeOffset.UtcNow, notes,
            items.Select((i, n) => new VisualAssessmentItem((VisualPart)n, i.Rating!.Value, i.Comment)).ToArray(),
            swollen, cracked, brokenHinge, missingCharger);
        if (!await assessments.InspectAsync(visual, ct))
            return StatusCode(409, "Oględziny zmieniły się lub brak badania. Odśwież stronę przed zapisem.");
        return RedirectToPage(null, null, new { id }, "inspection");
    }

    public List<Valuation> Quotes { get; private set; } = [];
    public List<ValuationDecision> Decisions { get; private set; } = [];
    public Dictionary<Guid, string> Authors { get; private set; } = [];
    [TempData] public string? PricingMessage { get; set; }
    public string Author(Guid? actor) => actor.HasValue ? Authors.GetValueOrDefault(actor.Value, "Pracownik") : "System";

    private async Task LoadAssessmentsAsync(Guid id, CancellationToken ct)
    {
        Assessments = await db.Assessments.AsNoTracking().Where(a => a.ReportId == id)
            .OrderByDescending(a => a.AssessedAtUtc).ThenByDescending(a => a.Id).ToListAsync(ct);
        Quotes = await db.Valuations.AsNoTracking().Where(v => v.ReportId == id).OrderByDescending(v => v.Id).ToListAsync(ct);
        Inspections = await db.Inspections.AsNoTracking().Where(v => v.ReportId == id).OrderByDescending(v => v.Version).ToListAsync(ct);
        if (Quotes.Count == 0 && Inspections.Count == 0) return;
        var ids = Quotes.Select(v => v.Id).ToArray();
        Decisions = await db.Decisions.AsNoTracking().Where(d => ids.Contains(d.ValuationId)).OrderByDescending(d => d.Id).ToListAsync(ct);
        var users = Quotes.Select(v => v.AuthorId).Concat(Decisions.Select(d => (Guid?)d.AuthorId)).Concat(Inspections.Select(i => (Guid?)i.AuthorId)).ToArray();
        Authors = await db.Users.Where(u => users.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }

    public async Task<IActionResult> OnPostQuoteAsync(Guid id, CancellationToken ct)
    {
        try { await pricing.Quote(id, Actor, ct); }
        catch (PricingException ex) { PricingMessage = ex.Message; }
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostPriceAsync(Guid id, long proposal, string action, string? price, string? reason, CancellationToken ct)
    {
        if (action is not ("approve" or "correct")) return BadRequest();
        try
        {
            await pricing.Decide(id, proposal, Actor, action == "approve" ? null : MarketModel.Amount(price), reason, ct);
            PricingMessage = "Zapisano decyzję o cenie.";
        }
        catch (PricingException ex) { PricingMessage = ex.Message; }
        return RedirectToPage(new { id });
    }

    public List<DeviceRow> Results { get; private set; } = [];
    public Device? Candidate { get; private set; }
    public bool Reveal { get; private set; }
    public int Number { get; private set; }
    public bool Searched { get; private set; }
    [BindProperty] public string? Query { get; set; }
    private Guid Actor => ((ApplicationUser)HttpContext.Items[typeof(ApplicationUser)]!).Id;

    public static string Reason(Contracts.DeviceInventory i) => DeviceHistory.Keys(i).Count == 0
        ? "Brak wiarygodnych identyfikatorów" : "Sprzeczne identyfikatory lub niepotwierdzone urządzenie";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Reports.Where(r => r.ReportId == id)
            .Select(r => new { r.ContentJson, r.DeviceId }).SingleOrDefaultAsync(ct);
        if (row == null) return NotFound();
        Data = DeviceHistory.Read(row.ContentJson);
        DeviceId = row.DeviceId;
        await LoadAssessmentsAsync(id, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostPdfAsync(Guid id, [FromServices] ReportExport export, CancellationToken ct)
    {
        var pdf = await export.GenerateAsync(id, Actor, ct);
        return pdf == null ? NotFound() : File(pdf.Bytes, "application/pdf", pdf.Name);
    }

    public async Task<IActionResult> OnPostDownloadAsync(Guid id, CancellationToken ct)
    {
        var bytes = await registry.DownloadAsync(id, Actor, ct);
        return bytes == null ? NotFound() : File(bytes, "application/json", $"raport-{id:D}.json");
    }

    private async Task<IActionResult> LoadAsync(Guid id, Guid? candidate, CancellationToken ct)
    {
        var json = await db.Reports.Where(r => r.ReportId == id && r.Status == AssignmentStatus.PendingIdentification)
            .Select(r => r.ContentJson).SingleOrDefaultAsync(ct);
        if (json == null) return NotFound();
        Data = DeviceHistory.Read(json);
        await LoadAssessmentsAsync(id, ct);
        if (candidate.HasValue)
        {
            Candidate = await db.Devices.AsNoTracking().Include(d => d.Identifiers)
                .SingleOrDefaultAsync(d => d.Id == candidate, ct);
            if (Candidate == null) return NotFound();
        }
        return Page();
    }

    public async Task<IActionResult> OnPostSearchAsync(Guid id, int number, CancellationToken ct)
    {
        Number = Math.Clamp(number, 1, 10000000);
        Searched = true;
        if (!string.IsNullOrWhiteSpace(Query))
            Results = await registry.SearchAsync(Query, null, null, null, false, Number, ct);
        return await LoadAsync(id, null, ct);
    }

    public Task<IActionResult> OnPostCompareAsync(Guid id, Guid? candidate, bool show, CancellationToken ct)
    {
        Reveal = show;
        return LoadAsync(id, candidate, ct);
    }

    public async Task<IActionResult> OnPostDecideAsync(Guid id, string decision, Guid? candidate,
        [FromForm] string? reason, CancellationToken ct)
    {
        if (!DeviceHistory.ValidReason(reason))
        {
            ModelState.AddModelError("", "Podaj uzasadnienie do 500 znaków.");
            return await LoadAsync(id, candidate, ct);
        }
        if ((decision == "assign" && candidate.HasValue) || (decision == "new" && candidate == null))
            return Finish(await registry.DecideAsync(id, candidate, Actor, reason, ct));
        return BadRequest();
    }

    private IActionResult Finish(bool success)
    {
        TempData["Notice"] = success ? "Zapisano decyzję." : "Nie zapisano decyzji. Sprawdź uzasadnienie i aktualny stan badania.";
        return RedirectToPage("/Index");
    }
}
