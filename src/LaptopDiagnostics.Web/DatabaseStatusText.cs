using LaptopDiagnostics.Application;

namespace LaptopDiagnostics.Web;

internal static class DatabaseStatusText
{
    internal static string Describe(DatabaseProbeResult result) => result.Failure switch
    {
        DatabaseFailure.None when result.IsAvailable => "Dostępna",
        DatabaseFailure.MissingConfiguration => "Brak konfiguracji połączenia.",
        DatabaseFailure.DisallowedDatabase => "Niedozwolona nazwa bazy dla tego środowiska.",
        DatabaseFailure.InvalidConnectionString => "Nieprawidłowy format ciągu połączenia.",
        DatabaseFailure.AuthenticationDenied => "Odmowa uwierzytelnienia.",
        DatabaseFailure.DatabaseNotFound => "Baza danych nie istnieje.",
        DatabaseFailure.PermissionDenied => "Brak uprawnień do bazy danych.",
        DatabaseFailure.Timeout => "Przekroczono czas oczekiwania.",
        DatabaseFailure.NetworkUnavailable => "Brak połączenia sieciowego z bazą.",
        _ => $"Inny błąd połączenia ({result.ExceptionType ?? "nieznany typ"})."
    };
}
