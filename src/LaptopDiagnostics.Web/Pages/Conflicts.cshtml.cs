using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Web.Pages;

[Authorize(Roles = AccountRules.Admin)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ConflictsModel(AppDbContext db, DeviceRegistry registry) : PageModel
{
    public record Conflict(Guid Id, Guid ReportId, DateTimeOffset Date, ImportChannel Channel);
    public List<Conflict> Rows { get; private set; } = [];
    public int Number { get; private set; }

    public async Task OnGetAsync(int number, CancellationToken ct)
    {
        Number = Math.Clamp(number, 1, 10000000);
        Rows = await db.Conflicts.OrderByDescending(c => c.ReceivedAtUtc).ThenBy(c => c.Id)
            .Skip((Number - 1) * DeviceRegistry.PageSize).Take(DeviceRegistry.PageSize + 1)
            .Select(c => new Conflict(c.Id, c.ReportId, c.ReceivedAtUtc, c.Channel)).ToListAsync(ct);
    }

    public async Task<IActionResult> OnPostDownloadAsync(Guid id, CancellationToken ct)
    {
        var bytes = await registry.DownloadAsync(id, ((ApplicationUser)HttpContext.Items[typeof(ApplicationUser)]!).Id, true, ct);
        return bytes == null ? NotFound() : File(bytes, "application/json", $"konflikt-{id:D}.json");
    }
}
