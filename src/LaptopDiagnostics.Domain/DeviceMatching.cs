namespace LaptopDiagnostics.Domain;

public sealed record IdentifierKey(IdentifierKind Kind, string Manufacturer, string Value);

public sealed record DeviceMatch(MatchKind Kind, Device? Device);

public static class DeviceMatching
{
    private static readonly HashSet<string> Placeholders = new(StringComparer.Ordinal)
    {
        "TO BE FILLED BY O.E.M.", "SYSTEM MANUFACTURER", "SYSTEM PRODUCT NAME", "SYSTEM VERSION",
        "DEFAULT STRING", "NOT APPLICABLE", "N/A", "NONE", "OEM", "O.E.M.", "NOT SPECIFIED",
        "UNDEFINED", "0", "UNKNOWN", "SYSTEM SERIAL NUMBER", "CHASSIS SERIAL NUMBER",
        "0123456789", "123456789"
    };

    private static string? Normalize(string? raw)
    {
        string? value = raw?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(value) || Placeholders.Contains(value) ? null : value;
    }

    public static IReadOnlyList<IdentifierKey> Keys(string? uuid, string? manufacturer, string? serial)
    {
        var keys = new List<IdentifierKey>();
        if (Guid.TryParse(uuid, out var guid) && guid != Guid.Empty && guid != Guid.AllBitsSet &&
            guid != Guid.Parse("03000200-0400-0500-0006-000700080009"))
            keys.Add(new(IdentifierKind.SmbiosUuid, "", guid.ToString("D").ToUpperInvariant()));

        if (Normalize(manufacturer) is { } maker && Normalize(serial) is { } number)
            keys.Add(new(IdentifierKind.SerialNumber, maker, number));
        return keys;
    }

    public static DeviceMatch Decide(IReadOnlyList<IdentifierKey> keys, IEnumerable<Device> candidates)
    {
        if (keys.Count == 0) return new(MatchKind.PendingReview, null);
        var matches = candidates.Where(device => device.Identifiers.Any(id =>
            keys.Any(key => Same(id, key)))).Take(2).ToArray();
        if (matches.Length == 0) return new(MatchKind.New, null);
        if (matches.Length > 1 || matches[0].Status != IdentificationStatus.Confirmed)
            return new(MatchKind.PendingReview, null);

        var device = matches[0];
        // An unseen identifier may fill a gap, but must never replace a known different one.
        foreach (var key in keys)
        {
            var known = device.Identifiers.Where(id => id.Kind == key.Kind).ToArray();
            if (known.Length > 0 && !known.Any(id => Same(id, key)))
                return new(MatchKind.PendingReview, null);
        }
        return new(MatchKind.Existing, device);
    }

    public static bool Same(DeviceIdentifier id, IdentifierKey key) =>
        id.Kind == key.Kind && id.Manufacturer == key.Manufacturer && id.Value == key.Value;
}
