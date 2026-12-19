using LaptopDiagnostics.Application;
using LaptopDiagnostics.Infrastructure;
using LaptopDiagnostics.Web;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);
var testing = builder.Environment.IsEnvironment("Testing");

// Keep connection strings independent of appsettings, launch profiles and command line overrides.
using var secrets = new ConfigurationManager();
if (builder.Environment.IsDevelopment())
    secrets.AddUserSecrets<Program>(optional: true, reloadOnChange: false);
secrets.AddEnvironmentVariables();
var connection = secrets.GetConnectionString(testing ? "TestConnection" : "DefaultConnection");

builder.Services.AddInfrastructure(testing ? DatabaseTarget.IntegrationTest : DatabaseTarget.Development, connection);
builder.Services.AddRazorPages();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("postgresql");

var app = builder.Build();
// S05.1 is local-only until the panel has authentication.
app.Use(async (context, next) =>
{
    var remote = context.Connection.RemoteIpAddress;
    if (remote != null && !System.Net.IPAddress.IsLoopback(remote))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});
app.UseHttpsRedirection();
app.UseStaticFiles();
app.MapRazorPages();
app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "text/plain; charset=utf-8";
        string status = report.Status.ToString();
        if (report.Status != HealthStatus.Healthy)
        {
            var descriptions = report.Entries.Values.Select(entry => entry.Description)
                .Where(description => !string.IsNullOrEmpty(description));
            status += " — " + string.Join("; ", descriptions);
        }
        await context.Response.WriteAsync(status);
    }
});
app.Run();

public partial class Program { }
