using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Infrastructure;

public sealed class StaffAccounts(AppDbContext db, UserManager<ApplicationUser> users)
{
    public async Task<bool> HasAdminAsync() =>
        (await users.GetUsersInRoleAsync(AccountRules.Admin)).Count > 0;

    public async Task<string?> CreateAsync(Guid? actor, string login, string displayName, string password, string role)
    {
        if (!AccountRules.ValidLogin(login)) return AccountRules.LoginHint;
        if (role is not (AccountRules.Admin or AccountRules.Employee) || string.IsNullOrWhiteSpace(displayName)
            || string.IsNullOrEmpty(password))
            return "Uzupełnij dane konta.";
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockAccountsAsync();
        if (actor.HasValue && !await ActiveAdminAsync(actor.Value)) return "Brak uprawnień.";
        if (actor == null && (role != AccountRules.Admin || await HasAdminAsync()))
            return "Administrator już istnieje.";
        var user = new ApplicationUser
        {
            Id = Guid.CreateVersion7(), UserName = login,
            DisplayName = displayName.Trim(), MustChangePassword = actor.HasValue
        };
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded) return LoginError(created, "Sprawdź dane konta i długość hasła (minimum 12 znaków).");
        if (!(await users.AddToRoleAsync(user, role)).Succeeded) return "Nie udało się przypisać roli.";
        db.Record(actor ?? user.Id, "CreateAccount", user.Id, role);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return null;
    }

    // Serialize bootstrap and administrative changes, including the last-admin check.
    private Task LockAccountsAsync() =>
        db.Database.ExecuteSqlRawAsync("LOCK TABLE laptopdiagnostics.users IN SHARE ROW EXCLUSIVE MODE");

    private Task<bool> ActiveAdminAsync(Guid id) =>
        (from user in db.Users
         join membership in db.UserRoles on user.Id equals membership.UserId
         join role in db.Roles on membership.RoleId equals role.Id
         where user.Id == id && user.Active && !user.MustChangePassword && role.Name == AccountRules.Admin
         select user.Id).AnyAsync();

    private static string LoginError(IdentityResult result, string fallback) =>
        result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.DuplicateUserName))
            ? "Login jest już zajęty." : fallback;

    public async Task<string?> ManageAsync(Guid actor, Guid id, string operation, string? password, string? login = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockAccountsAsync();
        if (!await ActiveAdminAsync(actor)) return "Brak uprawnień.";
        var user = await users.FindByIdAsync(id.ToString());
        if (user == null) return "Nie znaleziono konta.";
        var admins = await users.GetUsersInRoleAsync(AccountRules.Admin);
        bool admin = admins.Any(a => a.Id == id);
        if (operation is "Block" or "ChangeRole" &&
            !AccountRules.CanRestrict(actor, id, user.Active && admin, admins.Count(a => a.Active)))
            return "Nie można zmienić własnych uprawnień ani ograniczyć ostatniego administratora.";

        IdentityResult result;
        string outcome = "Success";
        switch (operation)
        {
            case "ChangeLogin":
                if (!AccountRules.ValidLogin(login)) return AccountRules.LoginHint;
                if (user.UserName == login) return "Podaj nowy login.";
                user.Email = null;
                user.EmailConfirmed = false;
                result = await users.SetUserNameAsync(user, login);
                if (!result.Succeeded) return LoginError(result, "Nie udało się zmienić loginu.");
                break;
            case "Block":
                user.Active = false;
                result = await users.UpdateSecurityStampAsync(user);
                break;
            case "Unlock":
                user.Active = true;
                user.LockoutEnd = null;
                user.AccessFailedCount = 0;
                result = await users.UpdateAsync(user);
                break;
            case "ChangeRole":
                var old = admin ? AccountRules.Admin : AccountRules.Employee;
                outcome = admin ? AccountRules.Employee : AccountRules.Admin;
                if (!(await users.RemoveFromRoleAsync(user, old)).Succeeded ||
                    !(await users.AddToRoleAsync(user, outcome)).Succeeded)
                    return "Zmiana roli nie powiodła się.";
                result = await users.UpdateSecurityStampAsync(user);
                break;
            case "ResetPassword":
                if (id == actor || string.IsNullOrEmpty(password)) return "Wybierz inne konto i podaj hasło tymczasowe.";
                user.MustChangePassword = true;
                var token = await users.GeneratePasswordResetTokenAsync(user);
                result = await users.ResetPasswordAsync(user, token, password);
                break;
            case "ResetPin":
                AgentPin.Reset(user);
                result = await users.UpdateAsync(user);
                break;
            default:
                return "Nieznana operacja.";
        }
        if (!result.Succeeded) return "Nie zapisano zmiany. Sprawdź dane i odśwież stronę.";
        db.Record(actor, operation, id, outcome);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return null;
    }
}
