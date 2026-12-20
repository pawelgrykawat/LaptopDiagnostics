using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Web.Pages;

[Authorize(Roles = AccountRules.Admin)]
public sealed class AdminModel(AppDbContext db, StaffAccounts accounts, UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn, AgentCertificate certificate) : PageModel
{
    public Contracts.AgentServer? Server => certificate.Server;
    public IActionResult OnGetConfiguration() => Server == null ? NotFound() :
        File(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Server, System.Text.Json.JsonSerializerOptions.Web),
            "application/json", "serwer.json");
    public Guid Actor => Guid.Parse(users.GetUserId(User)!);
    public List<ApplicationUser> Staff { get; private set; } = [];
    public HashSet<Guid> Admins { get; private set; } = [];

    public async Task OnGetAsync()
    {
        Staff = await db.Users.AsNoTracking().OrderBy(u => u.DisplayName).ToListAsync();
        Admins = (await users.GetUsersInRoleAsync(AccountRules.Admin)).Select(a => a.Id).ToHashSet();
    }

    public async Task<IActionResult> OnPostCreateAsync([FromForm] string login, string displayName, [FromForm] string password, string role)
    {
        TempData["Notice"] = await accounts.CreateAsync(Actor, login, displayName, password, role)
            ?? "Utworzono konto. Przy pierwszym logowaniu wymagana jest zmiana hasła.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostManageAsync(Guid id, string operation, [FromForm] string? password,
        [FromForm] string? login)
    {
        var error = await accounts.ManageAsync(Actor, id, operation, password, login);
        if (error == null && operation == "ChangeLogin" && id == Actor)
        {
            await signIn.SignOutAsync();
            TempData["Notice"] = "Zmieniono login. Zaloguj się ponownie nowym loginem.";
            return RedirectToPage("/Login");
        }
        TempData["Notice"] = error ?? "Zapisano zmianę.";
        return RedirectToPage();
    }
}
