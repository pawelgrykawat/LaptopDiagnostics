using LaptopDiagnostics.Application;
using LaptopDiagnostics.Infrastructure;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;

namespace LaptopDiagnostics.IntegrationTests;

public sealed class TestMigrationFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var services = new ServiceCollection()
            .AddInfrastructure(DatabaseTarget.IntegrationTest, TestDatabaseSettings.ReadConnectionString());
        var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<AppDbContext>();
    }
}
