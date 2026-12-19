using LaptopDiagnostics.Application;
using LaptopDiagnostics.Infrastructure;
using LaptopDiagnostics.Web;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication;

bool bootstrap = args.FirstOrDefault() == "create-admin";
var builder = WebApplication.CreateBuilder(bootstrap ? [] : args);
var testing = builder.Environment.IsEnvironment("Testing");

// Keep connection strings independent of appsettings, launch profiles and command line overrides.
using var secrets = new ConfigurationManager();
if (builder.Environment.IsDevelopment())
    secrets.AddUserSecrets<Program>(optional: true, reloadOnChange: false);
secrets.AddEnvironmentVariables();
var connection = secrets.GetConnectionString(testing ? "TestConnection" : "DefaultConnection");

builder.Services.AddInfrastructure(testing ? DatabaseTarget.IntegrationTest : DatabaseTarget.Development, connection);
builder.Services.AddRazorPages();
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
if (bootstrap)
{
    using var scope = app.Services.CreateScope();
    Environment.ExitCode = await AdminCommand.RunAsync(scope.ServiceProvider.GetRequiredService<StaffAccounts>(), args);
    return;
}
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
app.UseRouting();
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
