using System.Net;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LaptopDiagnostics.IntegrationTests;

public sealed class PostgreSqlFactAttribute : FactAttribute
{
    public PostgreSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestDatabaseSettings.ReadConnectionString()))
            Skip = "Brak ConnectionStrings:TestConnection w User Secrets projektu IntegrationTests lub środowisku.";
    }
}

public sealed class WebTests
{
    internal static WebApplicationFactory<Program> CreateHost(bool offline = false) =>
        CreateHost(TestDatabaseSettings.ReadConnectionString(), offline);

    private static WebApplicationFactory<Program> CreateHost(string? connectionString, bool offline) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureTestServices(services =>
            {
                // Replace the Web host's database options with the test project's settings.
                // The normal Infrastructure validation still enforces the test database.
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.AddInfrastructure(DatabaseTarget.IntegrationTest, connectionString);
                if (offline)
                {
                    services.Replace(ServiceDescriptor.Scoped<IDatabaseProbe, OfflineProbe>());
                    services.AddAuthentication(o => o.DefaultAuthenticateScheme = "Offline")
                        .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, OfflineAuth>("Offline", null);
                }
            });
        });

    internal static HttpClient Client(WebApplicationFactory<Program> host) =>
        host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    private static void AssertTestDatabase(WebApplicationFactory<Program> host)
    {
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(DatabaseTarget.IntegrationTest.Accepts(context.Database.GetDbConnection().Database),
            "Host testowy musi używać laptopdiagnostics_test.");
    }

    [PostgreSqlFact]
    public async Task HealthChecksTestDatabase()
    {
        await using var host = CreateHost();
        using var client = Client(host);
        using var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        Assert.Equal("Healthy", body);
        AssertTestDatabase(host);
    }

    [PostgreSqlFact]
    public async Task HomeShowsPostgreSqlVersion()
    {
        await using var host = CreateHost();
        using var client = Client(host);
        await AccountTests.LoginEmployee(host, client);
        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/"));
        Assert.Contains("LaptopDiagnostics — system główny", html);
        Assert.Contains("Dostępna", html);
        Assert.Contains("Wersja serwera PostgreSQL 18.", html);
        Assert.DoesNotContain("Password=", html, StringComparison.OrdinalIgnoreCase);
        AssertTestDatabase(host);
    }

    [Fact]
    public async Task RefusesWorkingDatabaseEvenWhenTestConnectionIsConfigured()
    {
        await using var host = CreateHost("Host=localhost;Database=laptopdiagnostics_dev;Username=synthetic",
            offline: false);
        using var client = Client(host);
        using var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy — Niedozwolona nazwa bazy dla tego środowiska.",
            await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OfflineProbeShowsUnavailableAndReturns503()
    {
        await using var host = CreateHost(offline: true);
        using var client = Client(host);
        Assert.Equal("Testing", host.Services.GetRequiredService<IWebHostEnvironment>().EnvironmentName);
        var page = WebUtility.HtmlDecode(await client.GetStringAsync("/"));
        Assert.Contains("Niedostępna", page);
        Assert.Contains("Odmowa uwierzytelnienia.", page);
        using var result = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.StatusCode);
        Assert.Equal("Unhealthy — Odmowa uwierzytelnienia.", await result.Content.ReadAsStringAsync());
    }

    private sealed class OfflineProbe : IDatabaseProbe
    {
        public Task<DatabaseProbeResult> ProbeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(DatabaseProbeResult.Failed(DatabaseFailure.AuthenticationDenied, "28P01"));
    }
}
