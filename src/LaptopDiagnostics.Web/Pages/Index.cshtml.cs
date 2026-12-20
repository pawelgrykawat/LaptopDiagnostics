using System.Data.Common;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LaptopDiagnostics.Web.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(ReportImport.MaxBytes + 65536)]
[RequestFormLimits(MultipartBodyLengthLimit = ReportImport.MaxBytes + 65536)]
public sealed class IndexModel(DeviceRegistry registry, ReportImport importer, AppDbContext db) : PageModel
{
    [BindProperty] public IFormFile? ReportFile { get; set; }
    public ImportResult? Outcome { get; private set; }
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
            Rows = await registry.SearchAsync(Query, Status, FromDate, ToDate, Oldest, Number, ct, includeUnassigned: true);
    }

    public async Task OnPostImportAsync(CancellationToken token)
    {
        var actor = ((ApplicationUser)HttpContext.Items[typeof(ApplicationUser)]!).Id;
        if (ReportFile == null || ReportFile.Length == 0)
            Outcome = ImportResult.Reject("Wybierz plik JSON.");
        else if (ReportFile.Length > ReportImport.MaxBytes)
            Outcome = ImportResult.Reject("Plik przekracza limit 5 MiB.");
        else
        {
            using var buffer = new MemoryStream((int)ReportFile.Length);
            await ReportFile.CopyToAsync(buffer, token);
            Outcome = await importer.ImportAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length),
                ImportChannel.File, token, actor);
        }
        if (Outcome.Status == ImportStatus.Rejected)
        {
            db.ChangeTracker.Clear();
            db.Record(actor, "Import", null, "Rejected");
            try { await db.SaveChangesAsync(token); }
            catch (Exception ex) when (ex is Microsoft.EntityFrameworkCore.DbUpdateException or DbException or TimeoutException)
            {
                Outcome = ImportResult.Reject($"{Outcome.Reason} Nie udało się zapisać zdarzenia w dzienniku.");
            }
        }
        await OnGetAsync(token);
    }
}
