namespace LaptopDiagnostics.Application;

public enum DatabaseTarget { Development, IntegrationTest }

public static class DatabasePolicy
{
    // Do not allow the integration host to fall back to the working database.
    public static bool Accepts(this DatabaseTarget target, string? database) => target switch
    {
        DatabaseTarget.Development => database == "laptopdiagnostics_dev",
        DatabaseTarget.IntegrationTest => database == "laptopdiagnostics_test",
        _ => false
    };
}

public interface IDatabaseProbe
{
    Task<Version?> GetServerVersionAsync(CancellationToken cancellationToken);
}
