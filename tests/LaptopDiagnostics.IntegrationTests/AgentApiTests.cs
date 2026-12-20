using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using LaptopDiagnostics.Contracts;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using LaptopDiagnostics.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static LaptopDiagnostics.IntegrationTests.AccountTests;

namespace LaptopDiagnostics.IntegrationTests;

public sealed partial class ReportImportTests
{
    private const string TestPin = "815362";
    private static async Task<ApplicationUser> Staff(WebApplicationFactory<Program> host, bool active = true,
        bool temporary = false, bool withPin = true)
    {
        var user = await Create(host, AccountRules.Employee);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Users.SingleAsync(u => u.Id == user.Id);
        row.Active = active;
        row.MustChangePassword = temporary;
        if (withPin) scope.ServiceProvider.GetRequiredService<AgentPin>().Set(row, TestPin);
        await db.SaveChangesAsync();
        return row;
    }

    private static Task<HttpResponseMessage> Open(HttpClient client, string login, string pin = TestPin) =>
        client.PostAsJsonAsync(AgentApi.Session, new SessionRequest { Login = login, Pin = pin });

    private static async Task<string> Authenticate(HttpClient client, ApplicationUser user)
    {
        using var result = await Open(client, user.UserName!);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var session = await result.Content.ReadFromJsonAsync<SessionResponse>();
        Assert.InRange(session!.ExpiresUtc!.Value, DateTimeOffset.UtcNow.AddHours(7.99), DateTimeOffset.UtcNow.AddHours(8.01));
        Assert.Equal(64, session.Token!.Length);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        return session.Token;
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, byte[] bytes) =>
        client.PostAsync(AgentApi.Reports, new ByteArrayContent(bytes));

    [PostgreSqlFact]
    public async Task SessionChecksInactiveTemporaryMissingPinAndPermanentLock()
    {
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        var valid = await Staff(host);
        var inactive = await Staff(host, active: false);
        var temporary = await Staff(host, temporary: true);
        var missing = await Staff(host, withPin: false);
        foreach (var login in new[] { inactive.UserName!, temporary.UserName!, missing.UserName!, Guid.NewGuid().ToString("N") })
        {
            using var response = await Open(client, login);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Nieprawidłowy login lub PIN", (await response.Content.ReadFromJsonAsync<SessionResponse>())!.Error);
        }
        for (int i = 0; i < 4; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Open(client, valid.UserName!, "111111")).StatusCode);
        Assert.Equal(423, (int)(await Open(client, valid.UserName!, "111111")).StatusCode);
        Assert.Equal(423, (int)(await Open(client, valid.UserName!)).StatusCode);
    }

    [PostgreSqlFact]
    public async Task ApiOnlyAcceptsBearerAndImportsExactBytesOnce()
    {
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, Sample)).StatusCode);
        await LoginEmployee(host, client);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, Sample)).StatusCode);
        var user = await Staff(host);
        var token = await Authenticate(client, user);
        using var original = await Send(client, Sample);
        Assert.Equal(new UploadResponse("Imported", null, "New"), await original.Content.ReadFromJsonAsync<UploadResponse>());
        using var duplicate = await Send(client, Sample);
        Assert.Equal("AlreadyImported", (await duplicate.Content.ReadFromJsonAsync<UploadResponse>())!.Status);
        Assert.Equal(LaptopDiagnostics.Application.ImportStatus.AlreadyImported, (await Import(Sample)).Status);
        using var conflict = await Send(client, Changed(r => r["agent"]!["version"] = "0.5.0"));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("Conflict", (await conflict.Content.ReadFromJsonAsync<UploadResponse>())!.Status);
        using var oversized = await Send(client, new byte[AgentApi.MaxBytes + 1]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        Assert.Equal("Rejected", (await oversized.Content.ReadFromJsonAsync<UploadResponse>())!.Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(client, [1, 2])).StatusCode);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var report = await db.Reports.SingleAsync();
        Assert.Equal(Sample, report.OriginalBytes);
        Assert.Equal(ImportChannel.Api, report.Channel);
        Assert.Equal(user.Id, report.ImportedByUserId);
        var session = await db.AgentSessions.SingleAsync(s => s.UserId == user.Id);
        Assert.Equal(SHA256.HashData(Convert.FromHexString(token)), session.TokenHash);
        var audit = await db.Audit.Where(a => a.UserId == user.Id).ToListAsync();
        Assert.Contains(audit, a => a.Action == "AgentSession" && a.Result == "Success");
        Assert.Contains(audit, a => a.Action == "Import" && a.Result == "Imported");
        Assert.DoesNotContain(token, JsonSerializer.Serialize(audit));
        Assert.DoesNotContain(TestPin, string.Join(" ", audit.Select(a => a.Result)));
    }

    [PostgreSqlFact]
    public async Task SessionsExpireAndAreRevokedByAdministrativeActionsAndPinChange()
    {
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        var actor = await Create(host, AccountRules.Admin);
        foreach (string change in new[] { "Expire", "Scope", "ResetPin", "SetPin", "Block", "ChangeRole" })
        {
            var user = await Staff(host);
            await Authenticate(client, user);
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var sessions = db.AgentSessions.Where(s => s.UserId == user.Id);
            var staff = scope.ServiceProvider.GetRequiredService<StaffAccounts>();
            switch (change)
            {
                case "Expire":
                    await sessions.ExecuteUpdateAsync(s => s.SetProperty(a => a.ExpiresUtc, DateTimeOffset.UtcNow.AddMinutes(-1)));
                    break;
                case "Scope":
                    await sessions.ExecuteUpdateAsync(s => s.SetProperty(a => a.Scope, "other"));
                    break;
                case "SetPin":
                    var row = await db.Users.SingleAsync(u => u.Id == user.Id);
                    scope.ServiceProvider.GetRequiredService<AgentPin>().Set(row, "851604");
                    await db.SaveChangesAsync();
                    break;
                default:
                    Assert.Null(await staff.ManageAsync(actor.Id, user.Id, change, null));
                    if (change == "Block") Assert.Null(await staff.ManageAsync(actor.Id, user.Id, "Unlock", null));
                    break;
            }
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, Sample)).StatusCode);
        }
    }

    [PostgreSqlFact]
    public async Task RateLimitsAreIndependentForNormalizedLoginAndAddress()
    {
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        var login = Guid.NewGuid().ToString("N");
        for (int i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await Open(client, login)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Open(client, login.ToUpperInvariant())).StatusCode);
        for (int i = 0; i < 19; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Open(client, Guid.NewGuid().ToString("N"))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Open(client, Guid.NewGuid().ToString("N"))).StatusCode);
    }
}
