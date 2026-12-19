using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LaptopDiagnostics.Web.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DevicesModel(DeviceRegistry registry) : PageModel
{
    [BindProperty] public string? Query { get; set; }
    [BindProperty] public IdentificationStatus? Status { get; set; }
    [BindProperty] public DateOnly? FromDate { get; set; }
    [BindProperty] public DateOnly? ToDate { get; set; }
    [BindProperty] public bool Oldest { get; set; }
    public int Number { get; private set; }
    public List<DeviceRow> Rows { get; private set; } = [];

    public Task OnGetAsync(CancellationToken ct) => OnPostAsync(1, ct);
    public async Task OnPostAsync(int number, CancellationToken ct)
    {
        Number = Math.Max(1, number);
        if (FromDate > ToDate) ModelState.AddModelError("", "Data początkowa jest późniejsza niż końcowa.");
        if (ModelState.IsValid)
            Rows = await registry.SearchAsync(Query, Status, FromDate, ToDate, Oldest, Number, ct);
    }
}
