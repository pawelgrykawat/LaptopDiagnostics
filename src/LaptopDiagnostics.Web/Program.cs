using LaptopDiagnostics.Application;
using LaptopDiagnostics.Infrastructure;
using LaptopDiagnostics.Web;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication;
using LaptopDiagnostics.Contracts;

if (args.FirstOrDefault() == "create-certificate")
{
    Environment.ExitCode = await AgentCertificate.RunAsync(args);
    return;
}
bool bootstrap = args.FirstOrDefault() == "create-admin";
bool reassess = args.FirstOrDefault() == "reassess";
bool demo = args is ["market-demo"];
bool pricing = args.FirstOrDefault() is "train-model" or "value-reports";
bool command = bootstrap || reassess || demo || pricing;
var builder = WebApplication.CreateBuilder(command ? [] : args);
var testing = builder.Environment.IsEnvironment("Testing");

// Keep connection strings independent of appsettings, launch profiles and command line overrides.
using var secrets = new ConfigurationManager();
if (builder.Environment.IsDevelopment())
    secrets.AddUserSecrets<Program>(optional: true, reloadOnChange: false);
secrets.AddEnvironmentVariables();
var connection = secrets.GetConnectionString(testing ? "TestConnection" : "DefaultConnection");

builder.Services.AddInfrastructure(testing ? DatabaseTarget.IntegrationTest : DatabaseTarget.Development, connection);
builder.Services.AddRazorPages();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<MarketService>();
var certificate = command ? new AgentCertificate() : AgentCertificate.Configure(builder, secrets);
builder.Services.AddSingleton(certificate);
builder.Services.AddAgentApi();
builder.Services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(options =>
{
    options.User.RequireUniqueEmail = false;
    // Keep Identity compatible with existing accounts until an administrator renames them.
    // StaffAccounts enforces the narrower login format on creation and rename.
    options.Password.RequiredLength = 12;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequireDigit = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireLowercase = false;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
}).AddEntityFrameworkStores<AppDbContext>().AddDefaultTokenProviders();
builder.Services.AddScoped<StaffAccounts>();
builder.Services.AddScoped<DeviceRegistry>();
builder.Services.AddScoped<AgentPin>();
builder.Services.AddScoped<PinVerifier>();
builder.Services.AddAuthorization(options => options.FallbackPolicy = new AuthorizationPolicyBuilder()
    .RequireAuthenticatedUser().Build());
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Login";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
    options.Events.OnValidatePrincipal = async context =>
    {
        // The anonymous health endpoint must work even when Identity cannot reach PostgreSQL.
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.RazorPages.PageActionDescriptor>() == null)
        {
            context.RejectPrincipal();
            return;
        }
        if (context.HttpContext.Items.ContainsKey(typeof(DatabaseProbeResult)))
        {
            // Only choose the outage message from the protected ticket. Never authorize a request with it.
            context.HttpContext.Items[typeof(PanelAvailability)] = context.Principal?.IsInRole(AccountRules.Admin);
            context.RejectPrincipal();
            return;
        }
        var manager = context.HttpContext.RequestServices.GetRequiredService<SignInManager<ApplicationUser>>();
        var user = await manager.ValidateSecurityStampAsync(context.Principal);
        if (user is not { Active: true })
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            return;
        }
        context.HttpContext.Items[typeof(ApplicationUser)] = user;
        context.ShouldRenew = true;
    };
});
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("postgresql");

var app = builder.Build();
if (pricing)
{
    await using var scope = app.Services.CreateAsyncScope();
    Environment.ExitCode = await PricingCommand.RunAsync(scope.ServiceProvider, args);
    return;
}
if (demo)
{
    await using var scope = app.Services.CreateAsyncScope();
    var preview = MarketParser.Demo();
    var batch = await scope.ServiceProvider.GetRequiredService<MarketService>()
        .ImportAsync(preview, Enumerable.Range(0, preview.Rows.Count).ToArray(), null, default);
    Console.WriteLine($"Dodano obserwacje syntetyczne: {batch.Observations.Count}");
    return;
}
if (reassess)
{
    await using var scope = app.Services.CreateAsyncScope();
    Environment.ExitCode = await AssessmentCommand.RunAsync(scope.ServiceProvider, args);
    return;
}
if (bootstrap)
{
    using var scope = app.Services.CreateScope();
    Environment.ExitCode = await AdminCommand.RunAsync(scope.ServiceProvider.GetRequiredService<StaffAccounts>(), args);
    return;
}
app.Use(async (context, next) =>
{
    var remote = context.Connection.RemoteIpAddress;
    var lan = certificate.Server is { } config && context.Connection.LocalPort == new Uri(config.Address).Port;
    var api = context.Request.Path.StartsWithSegments(AgentApi.Prefix);
    if ((lan && !api) || (remote != null && !System.Net.IPAddress.IsLoopback(remote) && !lan) ||
        (api && !context.Request.IsHttps))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    if (!api)
    {
        await next();
        return;
    }
    try { await next(); }
    catch (Exception) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
    {
        context.Response.Clear();
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
    }
});
app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseMiddleware<PanelAvailability>();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.Items[typeof(ApplicationUser)] is ApplicationUser { MustChangePassword: true } &&
        context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() == null &&
        context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.RazorPages.PageActionDescriptor>()
            ?.ViewEnginePath != "/ChangePassword")
    {
        context.Response.Redirect("/ChangePassword");
        return;
    }
    await next();
});
app.UseAuthorization();
app.MapRazorPages();
app.MapAgentApi();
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
}).AllowAnonymous();
app.Run();

public partial class Program { }
