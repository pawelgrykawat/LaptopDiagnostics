using LaptopDiagnostics.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace LaptopDiagnostics.Infrastructure;

public static class DatabaseServices
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services,
        DatabaseTarget target, string? connectionString)
    {
        string? validated = Validate(target, connectionString);
        services.AddDbContext<AppDbContext>(options => options.UseNpgsql(validated));
        services.AddScoped<IDatabaseProbe, DatabaseProbe>();
        return services;
    }

    private static string? Validate(DatabaseTarget target, string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString);
            if (!target.Accepts(settings.Database) || string.IsNullOrWhiteSpace(settings.Host)) return null;
            settings.Timeout = 5;
            settings.CommandTimeout = 5;
            return settings.ConnectionString;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            // A parser exception can contain parts of the supplied secret.
            return null;
        }
    }
}

internal sealed class DatabaseProbe(AppDbContext context) : IDatabaseProbe
{
    public async Task<Version?> GetServerVersionAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(context.Database.GetConnectionString())) return null;
        try
        {
            var connection = (NpgsqlConnection)context.Database.GetDbConnection();
            await connection.OpenAsync(cancellationToken);
            try
            {
                await using var command = new NpgsqlCommand("SELECT 1", connection);
                await command.ExecuteScalarAsync(cancellationToken);
                return connection.PostgreSqlVersion;
            }
            finally
            {
                await connection.CloseAsync();
            }
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException
            or ArgumentException or IOException)
        {
            return null;
        }
    }
}
