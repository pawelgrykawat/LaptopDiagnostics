using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LaptopDiagnostics.Web.Pages;

[AllowAnonymous]
public sealed class LoginModel(SignInManager<ApplicationUser> signIn, AppDbContext db) : PageModel
{
    public async Task<IActionResult> OnPostAsync([FromForm] string login, [FromForm] string password, string? returnUrl)
    {
        if (!ModelState.IsValid)
        {
            ModelState.Clear();
            ModelState.AddModelError("", "Podaj login i hasło.");
            return Page();
        }
        // Existing S07.1 logins can contain @ until renamed. Never look up by Email.
        var user = AccountRules.ValidLogin(login) || login.Contains('@')
            ? await signIn.UserManager.FindByNameAsync(login) : null;
        bool wasLocked = user != null && await signIn.UserManager.IsLockedOutAsync(user);
        var result = user is { Active: true }
            ? await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true)
            : Microsoft.AspNetCore.Identity.SignInResult.Failed;
        db.Record(user?.Id, "Login", user?.Id, result.Succeeded ? "Success" : "Failed");
        if (result.IsLockedOut && !wasLocked) db.Record(user?.Id, "PasswordLocked", user?.Id);
        await db.SaveChangesAsync();
        if (!result.Succeeded)
        {
            var message = result.IsLockedOut && user?.LockoutEnd is { } end
                ? $"Konto tymczasowo zablokowane po 5 nieudanych próbach. Spróbuj ponownie o {end.ToLocalTime():HH':'mm}"
                : "Nieprawidłowy login lub hasło.";
            ModelState.AddModelError("", message);
            return Page();
        }
        await signIn.SignInAsync(user!, isPersistent: false);
        if (user!.MustChangePassword) return RedirectToPage("/ChangePassword");
        return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToPage("/Index");
    }
}
