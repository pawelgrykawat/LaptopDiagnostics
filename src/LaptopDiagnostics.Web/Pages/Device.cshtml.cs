using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Web.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DeviceModel(AppDbContext db, DeviceRegistry registry) : PageModel
{
    public Device Device { get; private set; } = null!;
    public bool Reveal { get; private set; }
    public record Study(HardwareSnapshot Hardware, DateTimeOffset Date, string? Author, ImportChannel Channel,
        int Completed, AssignmentStatus Status);
    public List<Study> Studies { get; private set; } = [];
    public record ConfigurationGroup(List<Study> Studies, IReadOnlyList<ComponentChange> Changes);
    public List<ConfigurationGroup> Configurations { get; } = [];

    public async Task<IActionResult> OnPostConfirmAsync(Guid id, [FromForm] string? reason, CancellationToken ct)
    {
        var actor = ((ApplicationUser)HttpContext.Items[typeof(ApplicationUser)]!).Id;
        TempData["Notice"] = await registry.ConfirmAsync(id, actor, reason, ct)
            ? "Zapisano decyzję." : "Nie zapisano decyzji. Sprawdź uzasadnienie i stan urządzenia.";
        return RedirectToPage("/Device", new { id });
    }

    public Task<IActionResult> OnPostShowAsync(Guid id, CancellationToken ct)
    {
        Reveal = true;
        return OnGetAsync(id, ct);
    }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var device = await db.Devices.AsNoTracking().Include(d => d.Identifiers).SingleOrDefaultAsync(d => d.Id == id, ct);
        if (device == null) return NotFound();
        Device = device;
        Studies = await db.Reports.AsNoTracking().Where(r => r.DeviceId == id)
            .OrderBy(r => r.CreatedAtUtc).ThenBy(r => r.ReportId)
            .Select(r => new Study(r.Snapshot, r.CreatedAtUtc,
                db.Users.Where(u => u.Id == r.ImportedByUserId).Select(u => u.DisplayName).FirstOrDefault(),
                r.Channel, r.Benchmarks.Count(b => b.Status == "Completed"), r.Status)).ToListAsync(ct);
        foreach (var study in Studies)
        {
            var previous = Configurations.LastOrDefault();
            var changes = previous == null ? [] : DeviceHistory.Changes(previous.Studies[0].Hardware, study.Hardware);
            if (previous == null || changes.Count > 0)
                Configurations.Add(new([study], changes));
            else
                previous.Studies.Add(study);
        }
        return Page();
    }
}
