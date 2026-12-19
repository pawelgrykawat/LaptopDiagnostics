using LaptopDiagnostics.Application;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace LaptopDiagnostics.Web;

internal sealed class DatabaseHealthCheck(IDatabaseProbe database) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var result = await database.ProbeAsync(cancellationToken);
        return result.IsAvailable
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy(DatabaseStatusText.Describe(result));
    }
}
