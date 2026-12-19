using Microsoft.Extensions.Configuration;

namespace LaptopDiagnostics.IntegrationTests;

internal static class TestDatabaseSettings
{
    internal static string? ReadConnectionString()
    {
        using var configuration = new ConfigurationManager();
        configuration.AddUserSecrets<PostgreSqlFactAttribute>(optional: true, reloadOnChange: false);
        configuration.AddEnvironmentVariables();
        return configuration.GetConnectionString("TestConnection");
    }
}
