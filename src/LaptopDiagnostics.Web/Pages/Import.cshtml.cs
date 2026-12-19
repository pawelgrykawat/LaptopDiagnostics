using System.Data.Common;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LaptopDiagnostics.Web.Pages;

[RequestSizeLimit(ReportImport.MaxBytes + 65536)]
[RequestFormLimits(MultipartBodyLengthLimit = ReportImport.MaxBytes + 65536)]
public sealed class ImportModel(ReportImport importer, IReportStore store) : PageModel
{
    [BindProperty] public IFormFile? ReportFile { get; set; }
    public ImportResult? Outcome { get; private set; }
    public IReadOnlyList<RecentReport>? Reports { get; private set; }

    public Task OnGetAsync(CancellationToken token) => LoadRecentAsync(token);

    public async Task OnPostAsync(CancellationToken token)
    {
        if (ReportFile == null || ReportFile.Length == 0)
            Outcome = ImportResult.Reject("Wybierz plik JSON.");
        else if (ReportFile.Length > ReportImport.MaxBytes)
            Outcome = ImportResult.Reject("Plik przekracza limit 5 MiB.");
        else
        {
            using var buffer = new MemoryStream((int)ReportFile.Length);
            await ReportFile.CopyToAsync(buffer, token);
            Outcome = await importer.ImportAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length),
                ImportChannel.File, token);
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
