using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Web.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DeviceModel(AppDbContext db) : PageModel
{
    public Device Device { get; private set; } = null!;
    public bool Reveal { get; private set; }
    public record Study(HardwareSnapshot Hardware, DateTimeOffset Date, string? Author, ImportChannel Channel,
        int Completed, AssignmentStatus Status);
    public List<Study> Studies { get; private set; } = [];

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
        return Page();
    }
}
