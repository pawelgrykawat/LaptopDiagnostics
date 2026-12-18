using LaptopDiagnostics.Application;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LaptopDiagnostics.Web.Pages;

public sealed class IndexModel(IDatabaseProbe database) : PageModel
{
    public Version? ServerVersion { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        ServerVersion = await database.GetServerVersionAsync(cancellationToken);
}
