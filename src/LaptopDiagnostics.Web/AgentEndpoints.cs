using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.RateLimiting;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Contracts;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace LaptopDiagnostics.Web;

internal sealed class AgentAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, AgentSessions sessions) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string NameOfScheme = "AgentBearer";
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
        var id = await sessions.ResolveAsync(header[7..], Context.RequestAborted);
        if (!id.HasValue) return AuthenticateResult.Fail("Sesja agenta jest nieważna.");
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id.Value.ToString())], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}

internal sealed class SessionLimits : IDisposable
{
    private static PartitionedRateLimiter<string> Limit(int count) =>
        PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(key,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = count, Window = TimeSpan.FromMinutes(1) }));

    public PartitionedRateLimiter<string> Addresses { get; } = Limit(30);
    public PartitionedRateLimiter<string> Logins { get; } = Limit(10);
    public void Dispose()
    {
        Addresses.Dispose();
        Logins.Dispose();
    }
}

internal static class AgentEndpoints
{
    public static void AddAgentApi(this IServiceCollection services)
    {
        services.AddScoped<AgentSessions>();
        services.AddSingleton<SessionLimits>();
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, AgentAuthentication>(
            AgentAuthentication.NameOfScheme, null);
    }

    public static void MapAgentApi(this WebApplication app)
    {
        app.MapPost(AgentApi.Session, OpenAsync).AllowAnonymous();
        app.MapPost(AgentApi.Reports, UploadAsync).RequireAuthorization(
            new AuthorizationPolicyBuilder(AgentAuthentication.NameOfScheme).RequireAuthenticatedUser().Build());
    }

    private static async Task<IResult> OpenAsync(HttpContext context, AgentSessions sessions, SessionLimits limits,
        AppDbContext db, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        async Task<IResult> Deny(int code, string outcome)
        {
            db.Record(null, "AgentSession", null, outcome);
            await db.SaveChangesAsync(ct);
            return Results.Json(new SessionResponse { Error = code == 429 ?
                "Zbyt wiele prób. Spróbuj za minutę." : "Nieprawidłowy login lub PIN" }, statusCode: code);
        }
        using var address = limits.Addresses.AttemptAcquire(context.Connection.RemoteIpAddress?.ToString() ?? "local");
        if (!address.IsAcquired) return await Deny(429, "RateLimited");
        if (!context.Request.HasJsonContentType()) return await Deny(415, "Failed");
        SessionRequest? request;
        try
        {
            var bytes = await ReadAsync(context.Request, 2048, ct);
            if (bytes == null) return await Deny(413, "Failed");
            request = JsonSerializer.Deserialize<SessionRequest>(bytes, JsonSerializerOptions.Web);
        }
        catch (JsonException) { return await Deny(400, "Failed"); }
        if (request == null) return await Deny(400, "Failed");
        var key = AccountRules.ValidLogin(request.Login) ? request.Login.ToUpperInvariant() : "invalid";
        using var login = limits.Logins.AttemptAcquire(key);
        if (!login.IsAcquired) return await Deny(429, "RateLimited");
        var session = await sessions.OpenAsync(request.Login, request.Pin, ct);
        if (session.Token == null)
            return Results.Json(new SessionResponse { Error = session.Locked
                ? "PIN zablokowany. Ustaw nowy PIN w profilu lub poproś administratora o reset."
                : "Nieprawidłowy login lub PIN" }, statusCode: session.Locked ? 423 : 401);
        return Results.Ok(new SessionResponse { Token = session.Token, ExpiresUtc = session.Expires });
    }

    private static async Task<IResult> UploadAsync(HttpContext context, ReportImport importer, AppDbContext db,
        CancellationToken ct)
    {
        var actor = Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var bytes = await ReadAsync(context.Request, ReportImport.MaxBytes, ct);
        var result = bytes == null ? ImportResult.Reject("Plik przekracza limit 5 MiB.")
            : await importer.ImportAsync(bytes, ImportChannel.Api, ct, actor);
        if (result.Status == ImportStatus.Rejected)
        {
            db.ChangeTracker.Clear();
            db.Record(actor, "Import", null, "Rejected");
            await db.SaveChangesAsync(ct);
        }
        var reason = result.Status == ImportStatus.Conflict
            ? "Raport o tym identyfikatorze ma już inną treść. Wykonaj nowe badanie." : result.Reason;
        var response = new UploadResponse(result.Status.ToString(), reason, result.Match?.ToString());
        return Results.Json(response, statusCode: result.Status switch
        {
            ImportStatus.Conflict => 409, ImportStatus.Rejected => bytes == null ? 413 : 400, _ => 200
        });
    }

    private static async Task<byte[]?> ReadAsync(HttpRequest request, int limit, CancellationToken ct)
    {
        if (request.ContentLength > limit) return null;
        using var data = new MemoryStream();
        var buffer = new byte[Math.Min(limit + 1, 65536)];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (data.Length + read > limit) return null;
            data.Write(buffer, 0, read);
        }
        return data.ToArray();
    }
}
