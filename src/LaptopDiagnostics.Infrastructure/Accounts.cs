using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Infrastructure;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public bool Active { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public string? PinHash { get; set; }
    public int PinFailures { get; set; }
    public DateTimeOffset? PinChangedAtUtc { get; set; }
}

public sealed class AuditLog
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public DateTimeOffset OccurredAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public Guid? UserId { get; init; }
    public required string Action { get; init; }
    public Guid? ObjectId { get; init; }
    public required string Result { get; init; }
}

public static class AccountRules
{
    public const string Admin = "Administrator";
    public const string Employee = "Pracownik";
    public const string LoginHint = "Login musi mieć 3–32 znaki. Dozwolone są litery A–Z, cyfry, kropka, myślnik i podkreślenie.";

    public static bool ValidLogin(string? login) =>
        login is { Length: >= 3 and <= 32 } &&
        login.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    internal static IdentityRole<Guid> Role(string name, int number) => new(name)
    {
        Id = new Guid(number, 0, 0, new byte[8]),
        NormalizedName = name.ToUpperInvariant(),
        ConcurrencyStamp = name
    };

    public static bool CanRestrict(Guid actor, Guid target, bool activeAdmin, int activeAdmins) =>
        actor != target && (!activeAdmin || activeAdmins > 1);

    public static bool ValidPin(string? pin)
    {
        if (pin is not { Length: >= 6 and <= 8 } || !pin.All(char.IsAsciiDigit)) return false;
        return !pin.All(c => c == pin[0]) && !"012345678901234567".Contains(pin)
            && !"987654321098765432".Contains(pin);
    }
}

public sealed class AgentPin(IPasswordHasher<ApplicationUser> hasher)
{
    public bool Set(ApplicationUser user, string pin)
    {
        if (!AccountRules.ValidPin(pin)) return false;
        user.PinHash = hasher.HashPassword(user, pin);
        user.PinFailures = 0;
        user.PinChangedAtUtc = DateTimeOffset.UtcNow;
        return true;
    }

    public static void Reset(ApplicationUser user)
    {
        user.PinHash = null;
        user.PinFailures = 0;
        user.PinChangedAtUtc = DateTimeOffset.UtcNow;
    }

    public bool Check(ApplicationUser user, string pin)
    {
        if (!user.Active || user.MustChangePassword || user.PinFailures >= 5 || user.PinHash == null)
            return false;
        var result = hasher.VerifyHashedPassword(user, user.PinHash, pin);
        if (result == PasswordVerificationResult.Failed)
        {
            user.PinFailures++;
            return false;
        }
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PinHash = hasher.HashPassword(user, pin);
        user.PinFailures = 0;
        return true;
    }
}

public sealed class PinVerifier(AppDbContext db, AgentPin pins)
{
    public async Task<bool> VerifyAsync(Guid id, string pin, CancellationToken token = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(token);
        bool success = await VerifyLockedAsync(id, pin, token);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return success;
    }

    // Hold the user row until the caller commits both the attempt and any new session.
    internal async Task<bool> VerifyLockedAsync(Guid id, string pin, CancellationToken token)
    {
        var user = await db.Users.FromSqlInterpolated(
            $"SELECT * FROM laptopdiagnostics.users WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(token);
        if (user == null) return false;
        await db.Entry(user).ReloadAsync(token);
        int before = user.PinFailures;
        bool success = pins.Check(user, pin);
        if (before < 5 && user.PinFailures == 5) db.Record(id, "PinLocked", id);
        return success;
    }
}
