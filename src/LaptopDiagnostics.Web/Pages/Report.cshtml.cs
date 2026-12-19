using LaptopDiagnostics.Application;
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

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Reports.Where(r => r.ReportId == id)
            .Select(r => new { r.ContentJson, r.DeviceId }).SingleOrDefaultAsync(ct);
        if (row == null) return NotFound();
        Data = DeviceHistory.Read(row.ContentJson);
        DeviceId = row.DeviceId;
        return Page();
    }

    public async Task<IActionResult> OnPostDownloadAsync(Guid id, CancellationToken ct)
    {
        var bytes = await registry.DownloadAsync(id, ((ApplicationUser)HttpContext.Items[typeof(ApplicationUser)]!).Id, false, ct);
        return bytes == null ? NotFound() : File(bytes, "application/json", $"raport-{id:D}.json");
    }
}
