using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LaptopDiagnostics.Web.Pages;

public sealed class ChangePasswordModel(SignInManager<ApplicationUser> signIn, AppDbContext db) : PageModel
{
    public async Task<IActionResult> OnPostAsync([FromForm] string current, [FromForm] string password, [FromForm] string confirm)
    {
        var user = (ApplicationUser)HttpContext.Items[typeof(ApplicationUser)]!;
        if (!ModelState.IsValid || password != confirm || password == current)
        {
            ModelState.Clear();
            ModelState.AddModelError("", "Podaj nowe hasło i powtórz je identycznie.");
            return Page();
        }
        if (!(await signIn.CheckPasswordSignInAsync(user, current, true)).Succeeded)
        {
            db.Record(user.Id, "ConfirmPassword", user.Id, "Failed");
            if (await signIn.UserManager.IsLockedOutAsync(user)) db.Record(user.Id, "PasswordLocked", user.Id);
            await db.SaveChangesAsync();
            ModelState.AddModelError("", "Sprawdź aktualne hasło lub spróbuj później.");
            return Page();
        }
        await using var tx = await db.Database.BeginTransactionAsync();
        user.MustChangePassword = false;
        if (!(await signIn.UserManager.ChangePasswordAsync(user, current, password)).Succeeded)
        {
            ModelState.AddModelError("", "Zmiana nie powiodła się. Wymagane minimum 12 znaków.");
            return Page();
        }
        db.Record(user.Id, "ChangePassword", user.Id);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await signIn.RefreshSignInAsync(user);
        return RedirectToPage("/Profile");
    }
}
