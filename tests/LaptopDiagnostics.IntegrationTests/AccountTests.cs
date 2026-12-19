using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using LaptopDiagnostics.Infrastructure;
using LaptopDiagnostics.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static LaptopDiagnostics.IntegrationTests.WebTests;

namespace LaptopDiagnostics.IntegrationTests;

internal sealed class OfflineAuth(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logs, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logs, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "offline-test")], "Offline")), "Offline")));
}

public sealed class AccountTests
{
    private const string Secret = "syntheticpassword";
    private static string NewLogin() => Guid.NewGuid().ToString("N");

    internal static async Task<HttpResponseMessage> Post(HttpClient client, string path, Dictionary<string,string> data)
    {
        var html = await client.GetStringAsync(path.Split('?')[0]);
        var match = Regex.Match(html, """name="__RequestVerificationToken"[^>]+value="([^"]+)""");
        Assert.True(match.Success);
        data.Add("__RequestVerificationToken", match.Groups[1].Value);
        return await client.PostAsync(path, new FormUrlEncodedContent(data));
    }

    internal static Task<HttpResponseMessage> Login(HttpClient client, string login, string password = Secret) =>
        Post(client, "/Login", new() { ["login"] = login, ["password"] = password });

    internal static async Task<ApplicationUser> Create(WebApplicationFactory<Program> host, string role, string? legacy = null)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = legacy ?? NewLogin(),
            Email = legacy, DisplayName = "Test Employee" };
        Assert.True((await users.CreateAsync(user, Secret)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        return user;
    }

    internal static async Task<ApplicationUser> LoginEmployee(WebApplicationFactory<Program> host, HttpClient client)
    {
        var user = await Create(host, AccountRules.Employee);
        using var result = await Login(client, user.UserName!);
        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        return user;
    }

    [Fact]
    public void AdminCommandAcceptsOnlyValidLoginArgument()
    {
        Assert.Equal("Admin_1", AdminCommand.ParseLogin(["create-admin", "--login", "Admin_1"]));
        Assert.Null(AdminCommand.ParseLogin(["create-admin", "--email", "test@example.invalid"]));
        Assert.Null(AdminCommand.ParseLogin(["create-admin", "--login", "ab"]));
    }

    [PostgreSqlFact]
    public async Task LegacyAdminCanRenameSelfAndSignInWithNewCaseInsensitiveLogin()
    {
        await using var host = CreateHost();
        using var client = Client(host);
        string old = NewLogin() + "@example.invalid";
        var admin = await Create(host, AccountRules.Admin, old);
        Assert.Equal(HttpStatusCode.Redirect, (await Login(client, old)).StatusCode);
        using var scope = host.Services.CreateScope();
        var staff = scope.ServiceProvider.GetRequiredService<StaffAccounts>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        string taken = "abc" + NewLogin()[..16];
        Assert.Null(await staff.CreateAsync(admin.Id, taken, "Test", Secret, AccountRules.Employee));
        Assert.NotNull(await staff.CreateAsync(admin.Id, taken.ToUpperInvariant(), "Test", Secret, AccountRules.Employee));
        Assert.NotNull(await staff.CreateAsync(admin.Id, "bad@login", "Test", Secret, AccountRules.Employee));
        Assert.Null((await db.Users.AsNoTracking().SingleAsync(u => u.UserName == taken)).Email);
        Task<HttpResponseMessage> Rename(string login) => Post(client, "/Admin?handler=Manage", new()
            { ["id"] = admin.Id.ToString(), ["operation"] = "ChangeLogin", ["login"] = login });
        await Rename(taken.ToUpperInvariant());
        await Rename("bad+login");
        Assert.Equal(old, (await db.Users.AsNoTracking().SingleAsync(u => u.Id == admin.Id)).UserName);
        string next = "Admin-_" + NewLogin()[..16];
        Assert.Equal("/Login", (await Rename(next)).Headers.Location?.OriginalString);
        var saved = await db.Users.AsNoTracking().SingleAsync(u => u.Id == admin.Id);
        Assert.Equal(next, saved.UserName);
        Assert.Null(saved.Email);
        Assert.Null(saved.NormalizedEmail);
        var audit = await db.Audit.SingleAsync(a => a.ObjectId == admin.Id && a.Action == "ChangeLogin");
        Assert.Equal(admin.Id, audit.UserId);
        Assert.Equal("Success", audit.Result);
        Assert.Equal(HttpStatusCode.OK, (await Login(client, old)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Login(client, next.ToUpperInvariant())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Admin")).StatusCode);
    }

    [PostgreSqlFact]
    public async Task ProtectedPagesAndEmployeePermissions()
    {
        await using var host = CreateHost();
        using var client = Client(host);
        foreach (var path in new[] { "/", "/Index", "/Import", "/Profile", "/ChangePassword", "/Admin",
            "/Devices", "/Review", "/Conflicts", $"/Device/{Guid.NewGuid()}", $"/Report/{Guid.NewGuid()}", $"/Review/{Guid.NewGuid()}" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/Login", response.Headers.Location!.AbsolutePath);
        }
        foreach (var path in new[] { "/Login", "/Logout", "/health" })
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/Login", null)).StatusCode);
        await LoginEmployee(host, client);
        Assert.DoesNotContain("Administracja", await client.GetStringAsync("/"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Admin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/Admin?handler=Manage", null)).StatusCode);
        await Post(client, "/Logout", new());
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
    }

    private static async Task<string> FailedLoginPage(HttpClient client, string login, string password)
    {
        using var response = await Login(client, login, password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    [PostgreSqlFact]
    public async Task InactiveAccountAndUnknownLoginShowOnlyGenericError()
    {
        await using var host = CreateHost();
        using var client = Client(host);
        var user = await Create(host, AccountRules.Employee);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var account = await db.Users.SingleAsync(u => u.Id == user.Id);
        account.Active = false;
        account.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(10);
        await db.SaveChangesAsync();
        foreach (var login in new[] { user.UserName!, NewLogin() })
        {
            var page = await FailedLoginPage(client, login, Secret);
            Assert.Contains("<li>Nieprawidłowy login lub hasło.</li>", page);
            Assert.DoesNotContain("Spróbuj ponownie", page);
        }
    }

    [PostgreSqlFact]
    public async Task FiveFailuresLockPasswordAndAuditWithoutSecrets()
    {
        await using var host = CreateHost();
        using var client = Client(host);
        var user = await Create(host, AccountRules.Employee);
        for (int i = 0; i < 4; i++)
        {
            var page = await FailedLoginPage(client, user.UserName!, "syntheticwrong");
            Assert.Contains("<li>Nieprawidłowy login lub hasło.</li>", page);
            Assert.DoesNotContain("Spróbuj ponownie", page);
        }
        var fifth = await FailedLoginPage(client, user.UserName!, "syntheticwrong");
        var duringLockout = await FailedLoginPage(client, user.UserName!, Secret);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var locked = await db.Users.SingleAsync(u => u.Id == user.Id);
        Assert.InRange(locked.LockoutEnd!.Value, DateTimeOffset.UtcNow.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(16));
        var time = locked.LockoutEnd.Value.LocalDateTime.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var message = $"<li>Konto tymczasowo zablokowane po 5 nieudanych próbach. Spróbuj ponownie o {time}</li>";
        Assert.Contains(message, fifth);
        Assert.Contains(message, duringLockout);
        var events = await db.Audit.Where(a => a.UserId == user.Id).ToListAsync();
        Assert.Single(events, a => a.Action == "PasswordLocked");
        Assert.Equal(6, events.Count(a => a.Action == "Login" && a.Result == "Failed"));
        Assert.DoesNotContain("synthetic", JsonSerializer.Serialize(events));
    }

    [PostgreSqlFact]
    public async Task AdminCreationTemporaryPasswordPinAndRevocation()
    {
        await using var host = CreateHost();
        using var admin = Client(host);
        using var worker = Client(host);
        var actor = await Create(host, AccountRules.Admin);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var staff = scope.ServiceProvider.GetRequiredService<StaffAccounts>();
        Assert.Equal(1, await AdminCommand.RunAsync(staff, ["create-admin", "--login", NewLogin()]));
        Assert.NotNull(await staff.CreateAsync(null, NewLogin(), "Test", Secret, AccountRules.Admin));
        Assert.NotNull(await staff.ManageAsync(actor.Id, actor.Id, "Block", null));
        Assert.NotNull(await staff.ManageAsync(actor.Id, actor.Id, "ChangeRole", null));
        using var signed = await Login(admin, actor.UserName!);
        var cookie = signed.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(".AspNetCore.Identity.Application="));
        foreach (var flag in new[] { "httponly", "secure", "samesite=strict" })
            Assert.Contains(flag, cookie, StringComparison.OrdinalIgnoreCase);
        var login = NewLogin();
        using var created = await Post(admin, "/Admin?handler=Create", new()
        {
            ["login"] = login, ["displayName"] = "Temporary", ["password"] = Secret, ["role"] = AccountRules.Employee
        });
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        var id = await db.Users.Where(u => u.UserName == login).Select(u => u.Id).SingleAsync();
        Assert.Equal("/ChangePassword", (await Login(worker, login)).Headers.Location?.OriginalString);
        Assert.Equal("/ChangePassword", (await worker.GetAsync("/Import")).Headers.Location?.OriginalString);
        const string shortPassword = "abcdefghijk";
        using var rejected = await Post(worker, "/ChangePassword", new()
            { ["current"] = Secret, ["password"] = shortPassword, ["confirm"] = shortPassword });
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        Assert.Equal("/ChangePassword", (await worker.GetAsync("/")).Headers.Location?.OriginalString);
        const string changed = "syntheticabc";
        using var change = await Post(worker, "/ChangePassword", new()
            { ["current"] = Secret, ["password"] = changed, ["confirm"] = changed });
        Assert.Equal(HttpStatusCode.Redirect, change.StatusCode);
        const string pin = "82710435";
        using var denied = await Post(worker, "/Profile", new()
            { ["current"] = Secret, ["pin"] = pin, ["confirm"] = pin });
        Assert.Equal(HttpStatusCode.OK, denied.StatusCode);
        Assert.Null(await db.Users.Where(u => u.Id == id).Select(u => u.PinHash).SingleAsync());
        using var set = await Post(worker, "/Profile", new()
            { ["current"] = changed, ["pin"] = pin, ["confirm"] = pin });
        Assert.Equal(HttpStatusCode.Redirect, set.StatusCode);
        var verifier = scope.ServiceProvider.GetRequiredService<PinVerifier>();
        Assert.True(await verifier.VerifyAsync(id, pin));
        for (int i = 0; i < 5; i++) Assert.False(await verifier.VerifyAsync(id, "138024"));
        Assert.False(await verifier.VerifyAsync(id, pin));
        Assert.Equal(HttpStatusCode.OK, (await worker.GetAsync("/")).StatusCode);
        foreach (var operation in new[] { "ResetPin", "Block", "Unlock", "ChangeRole", "ResetPassword" })
        {
            using var saved = await Post(admin, "/Admin?handler=Manage", new()
                { ["operation"] = operation, ["id"] = id.ToString(), ["password"] = "syntheticreset" });
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
            if (operation == "Block") Assert.Equal(HttpStatusCode.Redirect, (await worker.GetAsync("/")).StatusCode);
        }
        var updated = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id);
        Assert.True(updated.MustChangePassword && updated.Active);
        Assert.Null(updated.PinHash);
        Assert.Equal(0, updated.PinFailures);
        var events = await db.Audit.Where(a => a.ObjectId == id).ToListAsync();
        foreach (var action in new[] { "CreateAccount", "Login", "ChangePassword", "SetPin", "PinLocked",
            "ResetPin", "Block", "Unlock", "ChangeRole", "ResetPassword" })
            Assert.Contains(events, a => a.Action == action);
        Assert.DoesNotContain("synthetic", JsonSerializer.Serialize(events));
        Assert.DoesNotContain(pin, JsonSerializer.Serialize(events));
    }
}
