using LaptopDiagnostics.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LaptopDiagnostics.Web.Pages;

public sealed class ProfileModel(SignInManager<ApplicationUser> signIn, AgentPin pins, AppDbContext db) : PageModel
{
    public ApplicationUser Account => (ApplicationUser)HttpContext.Items[typeof(ApplicationUser)]!;

    public async Task<IActionResult> OnPostAsync([FromForm] string current, [FromForm] string pin, [FromForm] string confirm)
    {
        if (!ModelState.IsValid || pin != confirm || !AccountRules.ValidPin(pin))
        {
            ModelState.Clear();
            ModelState.AddModelError("", "Wpisz dwukrotnie ten sam PIN z 6–8 cyfr. Unikaj powtórzeń i kolejnych cyfr.");
            return Page();
        }
        if (!(await signIn.CheckPasswordSignInAsync(Account, current, true)).Succeeded)
        {
            db.Record(Account.Id, "ConfirmPassword", Account.Id, "Failed");
            if (await signIn.UserManager.IsLockedOutAsync(Account)) db.Record(Account.Id, "PasswordLocked", Account.Id);
            await db.SaveChangesAsync();
            ModelState.AddModelError("", "Sprawdź hasło lub spróbuj ponownie później.");
            return Page();
        }
        pins.Set(Account, pin);
        db.Record(Account.Id, "SetPin", Account.Id);
        if (!(await signIn.UserManager.UpdateAsync(Account)).Succeeded)
        {
            ModelState.AddModelError("", "Nie udało się zmienić PIN-u. Odśwież stronę.");
            return Page();
        }
        TempData["Notice"] = "Zapisano PIN agenta.";
        return RedirectToPage();
    }
}
