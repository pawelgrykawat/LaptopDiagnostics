using System.Net;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LaptopDiagnostics.IntegrationTests;

public sealed class PostgreSqlFactAttribute : FactAttribute
{
    public PostgreSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ConnectionStrings__TestConnection")))
            Skip = "Brak ConnectionStrings__TestConnection dla laptopdiagnostics_test.";
    }
}

public sealed class WebTests
{
    private static WebApplicationFactory<Program> CreateHost(bool offline = false) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            if (offline)
                builder.ConfigureServices(services =>
                    services.Replace(ServiceDescriptor.Scoped<IDatabaseProbe, OfflineProbe>()));
        });

    private static HttpClient Client(WebApplicationFactory<Program> host) =>
        host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    private static void AssertTestDatabase(WebApplicationFactory<Program> host)
    {
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal("laptopdiagnostics_test", context.Database.GetDbConnection().Database);
    }

    [PostgreSqlFact]
    public async Task HealthChecksTestDatabase()
    {
        await using var host = CreateHost();
        AssertTestDatabase(host);
        using var client = Client(host);
        Assert.Equal("Healthy", await client.GetStringAsync("/health"));
    }

    [PostgreSqlFact]
    public async Task HomeShowsPostgreSqlVersion()
    {
        await using var host = CreateHost();
        AssertTestDatabase(host);
        using var client = Client(host);
        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/"));
        Assert.Contains("LaptopDiagnostics — system główny", html);
        Assert.Contains("Dostępna", html);
        Assert.Contains("Wersja serwera PostgreSQL 18.", html);
        Assert.DoesNotContain("Password=", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OfflineProbeShowsUnavailableAndReturns503()
    {
        await using var host = CreateHost(offline: true);
        using var client = Client(host);
        Assert.Equal("Testing", host.Services.GetRequiredService<IWebHostEnvironment>().EnvironmentName);
        Assert.Contains("Niedostępna", WebUtility.HtmlDecode(await client.GetStringAsync("/")));
        using var result = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.StatusCode);
        Assert.Equal("Unhealthy", await result.Content.ReadAsStringAsync());
    }

    private sealed class OfflineProbe : IDatabaseProbe
    {
        public Task<Version?> GetServerVersionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<Version?>(null);
    }
}
