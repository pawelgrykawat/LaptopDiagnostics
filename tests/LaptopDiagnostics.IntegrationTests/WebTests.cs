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
    public async Task HomeShowsLaptopListAndImportInsteadOfDatabaseVersion()
    {
        await using var host = CreateHost();
        using var client = Client(host);
        await AccountTests.LoginEmployee(host, client);
        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/"));
        Assert.Contains("LaptopDiagnostics — system główny", html);
        Assert.Contains("Laptopy", html);
        Assert.Contains("Importuj raport", html);
        Assert.Contains("Tylko wymagające weryfikacji", html);
        Assert.Contains("Ostatnie badanie (UTC)", html);
        Assert.DoesNotContain("Wersja serwera PostgreSQL", html);
        using var scope = host.Services.CreateScope();
        var probe = scope.ServiceProvider.GetRequiredService<IDatabaseProbe>();
        Assert.Equal(18, (await probe.ProbeAsync(default)).ServerVersion?.Major);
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
        foreach (var path in new[] { "/", "/Profile", "/Login", "/Logout", $"/Report/{Guid.NewGuid()}" })
        {
            using var response = await client.GetAsync(path);
            var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.Contains("alert-danger", page);
            Assert.Contains("Baza danych jest niedostępna.", page);
            Assert.DoesNotContain("Odmowa uwierzytelnienia.", page);
            Assert.DoesNotContain("28P01", page);
        }
        using var result = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.StatusCode);
        Assert.Equal("Unhealthy — Odmowa uwierzytelnienia.", await result.Content.ReadAsStringAsync());
    }

    [PostgreSqlFact]
    public async Task OutageBannerRestrictsCauseToAdminAndSessionsRecover()
    {
        var probe = new SwitchingProbe();
        await using var original = CreateHost();
        await using var host = original.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IDatabaseProbe>(probe))));
        using var admin = Client(host);
        using var employee = Client(host);
        var account = await AccountTests.Create(host, AccountRules.Admin);
        await AccountTests.Login(admin, account.UserName!);
        await AccountTests.LoginEmployee(host, employee);
        probe.Offline = true;
        foreach (var client in new[] { admin, employee })
        {
            using var response = await client.GetAsync("/Profile");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.Contains("Baza danych jest niedostępna.", page);
            Assert.Equal(client == admin, page.Contains("Odmowa uwierzytelnienia."));
            Assert.DoesNotContain("Zapisz PIN", page);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health")).StatusCode);
        }
        probe.Offline = false;
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/Admin")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await employee.GetAsync("/Profile")).StatusCode);
    }

    private sealed class SwitchingProbe : IDatabaseProbe
    {
        public bool Offline { get; set; }
        public Task<DatabaseProbeResult> ProbeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Offline ? DatabaseProbeResult.Failed(DatabaseFailure.AuthenticationDenied)
                : new DatabaseProbeResult(new Version(18, 0), DatabaseFailure.None));
    }

    private sealed class OfflineProbe : IDatabaseProbe
    {
        public Task<DatabaseProbeResult> ProbeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(DatabaseProbeResult.Failed(DatabaseFailure.AuthenticationDenied, "28P01"));
    }
}
