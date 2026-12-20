using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Web.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReportModel(AppDbContext db, DeviceRegistry registry) : PageModel
{
    public Contracts.DiagnosticReport Data { get; private set; } = null!;
    public Guid? DeviceId { get; private set; }
    public List<TechnicalAssessment> Assessments { get; private set; } = [];

    private async Task LoadAssessmentsAsync(Guid id, CancellationToken ct) =>
        Assessments = await db.Assessments.AsNoTracking().Where(a => a.ReportId == id)
            .OrderByDescending(a => a.AssessedAtUtc).ThenByDescending(a => a.Id).ToListAsync(ct);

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
