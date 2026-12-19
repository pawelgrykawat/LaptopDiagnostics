using LaptopDiagnostics.Application;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LaptopDiagnostics.Web.Pages;

public sealed class IndexModel(IDatabaseProbe database) : PageModel
{
    public DatabaseProbeResult Result { get; private set; } =
        DatabaseProbeResult.Failed(DatabaseFailure.MissingConfiguration);
    public string StatusDescription => DatabaseStatusText.Describe(Result);

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        Result = await database.ProbeAsync(cancellationToken);
}
