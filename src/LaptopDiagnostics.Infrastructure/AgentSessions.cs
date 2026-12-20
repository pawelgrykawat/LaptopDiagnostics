using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Infrastructure;

public sealed class AgentSession
{
    public const string Upload = "reports:upload";
    public required byte[] TokenHash { get; init; }
    public required Guid UserId { get; init; }
    public required string Scope { get; init; }
    public required DateTimeOffset ExpiresUtc { get; init; }
    public required string SecurityStamp { get; init; }
    public required DateTimeOffset PinChangedAtUtc { get; init; }
}

public sealed class AgentSessions(AppDbContext db, UserManager<ApplicationUser> users, PinVerifier verifier)
{
    public async Task<(string? Token, DateTimeOffset? Expires, bool Locked)> OpenAsync(
        string? login, string? pin, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = AccountRules.ValidLogin(login) ? await users.FindByNameAsync(login!) : null;
        bool verified = user != null && !string.IsNullOrEmpty(pin)
            && await verifier.VerifyLockedAsync(user.Id, pin, ct)
            && user.NormalizedUserName == users.NormalizeName(login);
        bool locked = user is { Active: true, MustChangePassword: false, PinHash: not null, PinFailures: >= 5 };
        string? token = null;
        DateTimeOffset? expires = null;
        if (verified && user is { SecurityStamp: not null, PinChangedAtUtc: not null })
        {
            var bytes = RandomNumberGenerator.GetBytes(32);
            token = Convert.ToHexString(bytes);
            expires = DateTimeOffset.UtcNow.AddHours(8);
            await db.AgentSessions.Where(s => s.ExpiresUtc <= DateTimeOffset.UtcNow).ExecuteDeleteAsync(ct);
            db.AgentSessions.Add(new AgentSession
            {
                TokenHash = SHA256.HashData(bytes), Scope = AgentSession.Upload, ExpiresUtc = expires.Value,
                UserId = user.Id, SecurityStamp = user.SecurityStamp, PinChangedAtUtc = user.PinChangedAtUtc.Value
            });
        }
        db.Record(user?.Id, "AgentSession", user?.Id, token != null ? "Success" : locked ? "Locked" : "Failed");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (token, expires, locked);
    }

    public Task<Guid?> ResolveAsync(string token, CancellationToken ct)
    {
        if (token.Length != 64 || !token.All(char.IsAsciiHexDigit)) return Task.FromResult<Guid?>(null);
        var hash = SHA256.HashData(Convert.FromHexString(token));
        // Identity rotates SecurityStamp on block and role change. PIN changes have an independent timestamp.
        return (from session in db.AgentSessions
                join user in db.Users on session.UserId equals user.Id
                where session.TokenHash == hash && session.Scope == AgentSession.Upload &&
                    session.ExpiresUtc > DateTimeOffset.UtcNow && user.Active && !user.MustChangePassword &&
                    user.PinHash != null && user.PinFailures < 5 && user.SecurityStamp == session.SecurityStamp &&
                    user.PinChangedAtUtc == session.PinChangedAtUtc
                select (Guid?)session.UserId).SingleOrDefaultAsync(ct);
    }
}
