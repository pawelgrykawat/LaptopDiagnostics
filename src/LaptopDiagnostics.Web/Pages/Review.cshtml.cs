using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Web.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReviewModel(AppDbContext db, DeviceRegistry registry) : PageModel
{
    public record Pending(Guid Id, DateTimeOffset Date, string? Manufacturer, string? Model, string Reason);
    public List<Pending> Queue { get; } = [];
    public List<DeviceRow> Devices { get; private set; } = [];
    public List<DeviceRow> Results { get; private set; } = [];
    public Device? Candidate { get; private set; }
    public Contracts.DiagnosticReport? Report { get; private set; }
    public bool Reveal { get; private set; }
    public int Number { get; private set; }
    public bool MoreReports { get; private set; }
    public bool Searched { get; private set; }
    [BindProperty] public string? Query { get; set; }
    private Guid Actor => ((ApplicationUser)HttpContext.Items[typeof(ApplicationUser)]!).Id;

    public static string Reason(Contracts.DeviceInventory i) => DeviceHistory.Keys(i).Count == 0
        ? "Brak wiarygodnych identyfikatorów" : "Sprzeczne identyfikatory lub niepotwierdzone urządzenie";

    public async Task<IActionResult> OnGetAsync(Guid? id, int number, CancellationToken ct)
    {
        if (id.HasValue) return await LoadAsync(id.Value, null, ct);
        Number = Math.Clamp(number, 1, 10000000);
        var pending = db.Reports.Where(r => r.Status == AssignmentStatus.PendingIdentification)
            .OrderBy(r => r.ImportedAtUtc).ThenBy(r => r.ReportId)
            .Skip((Number - 1) * DeviceRegistry.PageSize).Take(DeviceRegistry.PageSize + 1)
            .Select(r => new { r.ReportId, r.CreatedAtUtc, r.Snapshot.Manufacturer, r.Snapshot.Model, r.ContentJson });
        await foreach (var row in pending.AsAsyncEnumerable().WithCancellation(ct))
        {
            if (Queue.Count == DeviceRegistry.PageSize) { MoreReports = true; break; }
            Queue.Add(new(row.ReportId, row.CreatedAtUtc, row.Manufacturer, row.Model,
                Reason(DeviceHistory.Read(row.ContentJson).Inventory)));
        }
        Devices = await registry.SearchAsync(null, IdentificationStatus.PendingReview, null, null, true, Number, ct);
        return Page();
    }

    private async Task<IActionResult> LoadAsync(Guid id, Guid? candidate, CancellationToken ct)
    {
        var json = await db.Reports.Where(r => r.ReportId == id && r.Status == AssignmentStatus.PendingIdentification)
            .Select(r => r.ContentJson).SingleOrDefaultAsync(ct);
        if (json == null) return NotFound();
        Report = DeviceHistory.Read(json);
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

    public async Task<IActionResult> OnPostConfirmAsync(Guid device, [FromForm] string? reason, CancellationToken ct) =>
        Finish(await registry.ConfirmAsync(device, Actor, reason, ct));

    private IActionResult Finish(bool success)
    {
        TempData["Notice"] = success ? "Zapisano decyzję." : "Nie zapisano decyzji. Sprawdź uzasadnienie i aktualny stan kolejki.";
        return RedirectToPage("/Review", new { id = (Guid?)null });
    }
}
