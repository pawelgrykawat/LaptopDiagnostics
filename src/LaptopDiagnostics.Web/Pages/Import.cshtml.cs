using System.Data.Common;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LaptopDiagnostics.Web.Pages;

[RequestSizeLimit(ReportImport.MaxBytes + 65536)]
[RequestFormLimits(MultipartBodyLengthLimit = ReportImport.MaxBytes + 65536)]
public sealed class ImportModel(ReportImport importer, IReportStore store, AppDbContext db) : PageModel
{
    [BindProperty] public IFormFile? ReportFile { get; set; }
    public ImportResult? Outcome { get; private set; }
    public IReadOnlyList<RecentReport>? Reports { get; private set; }

    public Task OnGetAsync(CancellationToken token) => LoadRecentAsync(token);

    public async Task OnPostAsync(CancellationToken token)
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
        await LoadRecentAsync(token);
    }

    private async Task LoadRecentAsync(CancellationToken token)
    {
        try { Reports = await store.RecentAsync(token); }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException)
        {
            Reports = null;
        }
    }
}
