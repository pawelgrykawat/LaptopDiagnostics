using LaptopDiagnostics.Application;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace LaptopDiagnostics.Web;

internal sealed class DatabaseHealthCheck(IDatabaseProbe database) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default) =>
        await database.GetServerVersionAsync(cancellationToken) is not null
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy();
}
