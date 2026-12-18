using LaptopDiagnostics.Application;
using LaptopDiagnostics.Infrastructure;
using LaptopDiagnostics.Web;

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
app.UseHttpsRedirection();
app.UseStaticFiles();
app.MapRazorPages();
app.MapHealthChecks("/health");
app.Run();

public partial class Program { }
