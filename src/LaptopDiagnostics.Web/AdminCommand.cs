using System.Text;
using LaptopDiagnostics.Infrastructure;

namespace LaptopDiagnostics.Web;

public static class AdminCommand
{
    public static string? ParseLogin(string[] args) =>
        args is ["create-admin", "--login", var login] && AccountRules.ValidLogin(login) ? login : null;

    public static async Task<int> RunAsync(StaffAccounts accounts, string[] args)
    {
        if (await accounts.HasAdminAsync())
        {
            Console.Error.WriteLine("Administrator już istnieje.");
            return 1;
        }
        var login = ParseLogin(args);
        if (login == null || Console.IsInputRedirected)
        {
            Console.Error.WriteLine($"Użyj interaktywnego terminala i argumentów create-admin --login login. {AccountRules.LoginHint}");
            return 1;
        }
        Console.Write("Imię i nazwisko: ");
        string name = Console.ReadLine() ?? "";
        string password = ReadHidden("Hasło (minimum 12 znaków): ");
        if (password != ReadHidden("Powtórz hasło: "))
        {
            Console.Error.WriteLine("Hasła różnią się.");
            return 1;
        }
        var error = await accounts.CreateAsync(null, login, name, password, AccountRules.Admin);
        Console.WriteLine(error ?? "Utworzono administratora.");
        return error == null ? 0 : 1;
    }

    internal static string ReadHidden(string prompt)
    {
        Console.Write(prompt);
        var input = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace && input.Length > 0) input.Length--;
            if (!char.IsControl(key.KeyChar)) input.Append(key.KeyChar);
        }
        Console.WriteLine();
        return input.ToString();
    }
}
