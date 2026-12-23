using LaptopDiagnostics.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace LaptopDiagnostics.Infrastructure;

public static class DatabaseServices
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services,
        DatabaseTarget target, string? connectionString)
    {
        var (validated, failure) = Validate(target, connectionString);
        services.AddDbContext<AppDbContext>(options => options.UseNpgsql(validated,
            postgres => postgres.MigrationsHistoryTable("migration_history", AppDbContext.Schema)));
        services.AddLogging();
        services.AddSingleton(new DatabaseConfiguration(failure));
        services.AddScoped<IDatabaseProbe, DatabaseProbe>();
        services.AddScoped<IReportStore, ReportStore>();
        services.AddScoped<ReportImport>();
        services.AddScoped<ReportExport>();
        services.AddScoped<AssessmentService>();
        services.AddScoped<ValuationService>();
        return services;
    }

    internal static (string? ConnectionString, DatabaseProbeResult? Failure) Validate(
        DatabaseTarget target, string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return (null, DatabaseProbeResult.Failed(DatabaseFailure.MissingConfiguration));
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString);
            if (!target.Accepts(settings.Database))
                return (null, DatabaseProbeResult.Failed(DatabaseFailure.DisallowedDatabase));
            if (string.IsNullOrWhiteSpace(settings.Host))
                return (null, DatabaseProbeResult.Failed(DatabaseFailure.InvalidConnectionString));
            settings.Timeout = 5;
            settings.CommandTimeout = 5;
            return (settings.ConnectionString, null);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            // A parser exception can contain parts of the supplied secret.
            return (null, DatabaseProbeResult.Failed(DatabaseFailure.InvalidConnectionString,
                exceptionType: ex.GetType().Name));
        }
    }
}

internal sealed record DatabaseConfiguration(DatabaseProbeResult? Failure);

internal sealed class DatabaseProbe(AppDbContext context, DatabaseConfiguration configuration,
    ILogger<DatabaseProbe> logger) : IDatabaseProbe
{
    public async Task<DatabaseProbeResult> ProbeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (configuration.Failure is { } failure) return ReportFailure(failure);
        try
        {
            var connection = (NpgsqlConnection)context.Database.GetDbConnection();
            await connection.OpenAsync(cancellationToken);
            try
            {
                await using var command = new NpgsqlCommand("SELECT 1", connection);
                await command.ExecuteScalarAsync(cancellationToken);
                return new(connection.PostgreSqlVersion, DatabaseFailure.None);
            }
            finally
            {
                await connection.CloseAsync();
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return ReportFailure(DatabaseFailureClassifier.Classify(ex));
        }
    }

    private DatabaseProbeResult ReportFailure(DatabaseProbeResult result)
    {
        // Never pass the original exception or connection string to the logger.
        logger.LogWarning("PostgreSQL: {Category}; SqlState={SqlState}; ExceptionType={ExceptionType}",
            result.Failure, result.SqlState ?? "-", result.ExceptionType ?? "-");
        return result;
    }
}
