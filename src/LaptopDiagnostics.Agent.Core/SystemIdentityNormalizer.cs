namespace LaptopDiagnostics.Agent.Core;

internal static class SystemIdentityNormalizer
{
    // Firmware placeholder heuristic to validate on physical laptops.
    private static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "To be filled by O.E.M.",
        "System manufacturer",
        "System Product Name",
        "System Version",
        "Default string",
        "Not Applicable",
        "N/A",
        "None",
        "OEM",
        "O.E.M.",
        "Not Specified",
        "Undefined",
        "0",
        "Unknown"
    };

    public static string? Normalize(string? rawValue)
    {
        string? value = rawValue?.Trim();
        return string.IsNullOrEmpty(value) || Placeholders.Contains(value)
            ? null
            : value;
    }
}
