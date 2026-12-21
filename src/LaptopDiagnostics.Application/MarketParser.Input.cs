using System.Globalization;
using System.Text;
using LaptopDiagnostics.Domain;
using Microsoft.VisualBasic.FileIO;

namespace LaptopDiagnostics.Application;

public static partial class MarketParser
{
    private const string Amount = @"(?:\d{1,3}(?:[ .]\d{3})+|\d+)(?:[,.]\d{1,2})?";
    public static decimal? Price(string value)
    {
        var match = Find(Clean(value), "^(" + Amount + @")\s*(?:zł|PLN)?$");
        string n = match.Groups[1].Value.Replace(" ", "");
        if (n.Contains(',') || n.Length - n.LastIndexOf('.') == 4) n = n.Replace(".", "");
        return decimal.TryParse(n.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
            out var price) && price is > 0 and < 10000000000m ? price : null;
    }

    private static void Add(MarketPreview preview, int index, string title, string price, string currency,
        string state, string source, DateOnly date)
    {
        if (preview.Rows.Count + preview.Errors.Count >= 500) throw new FormatException("Limit to 500 ofert.");
        string? error = !currency.Equals("PLN", StringComparison.OrdinalIgnoreCase) ? "Dozwolone są wyłącznie ceny PLN."
            : Price(price) == null ? "Nieprawidłowa cena."
            : title.Length is < 3 or > 350 || source.Length is < 1 or > 100 || state.Length > 100
                ? "Sprawdź tytuł, źródło i stan."
            : date == default || date > DateOnly.FromDateTime(DateTime.UtcNow) ? "Wymagana data RRRR-MM-DD do dziś."
            : Find(title + " " + source, @"https?://|www\.|@|\p{Cc}").Success ? "Usuń odnośniki lub dane kontaktowe." : null;
        if (error != null) { preview.Errors.Add($"Wiersz {index}: {error}"); return; }
        decimal amount = Price(price)!.Value;
        string key = Hash(Clean(source).ToUpperInvariant() + "\n" + Clean(title).Normalize().ToUpperInvariant());
        var features = Features(title, state);
        preview.Rows.Add(new MarketObservation
        {
            Observed = date,
            Price = amount,
            Title = title,
            Source = source,
            Features = features,
            OfferKey = key,
            Fingerprint = Hash(key + amount.ToString("F2", CultureInfo.InvariantCulture)),
            Excluded = features.Exclusions.Length > 0,
            IsSynthetic = preview.Channel == MarketChannel.Synthetic
        });
    }

    public static MarketPreview Paste(string text, string source, string? name = null)
    {
        if (!Sources.Contains(source) || name?.Length > 60 || Find(name ?? "", @"https?:|@|\p{Cc}").Success)
            throw new FormatException("Sprawdź źródło i jego nazwę.");
        if (!string.IsNullOrWhiteSpace(name)) source += " · " + Clean(name);
        var result = new MarketPreview(source, MarketChannel.Paste, [], []);
        var lines = Lines(text);
        int start = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var match = Find(Clean(lines[i]), @"^(?:-\d+%\s*)?(" + Amount + @")\s*(zł|PLN|EUR|USD|GBP|€|\$)(?:kup teraz)?$");
            if (!match.Success || i == start || lines[i - 1].StartsWith("Cena nowego", StringComparison.OrdinalIgnoreCase)
                || Price(match.Groups[1].Value) == null) continue;
            int title = -1;
            int lower = start;
            start = i + 1;
            for (int j = i - 1; j >= Math.Max(lower, i - 32); j--)
            {
                string s = lines[j];
                // A repeated title after the previous price belongs to its delivery card.
                if (Find(s, @"^(?:dostawa |darmowa dostawa|cena z 30 dni|rekomendacje)|zł z (?:dostawą|pakietem)").Success) break;
                if (j > 0 && lines[j - 1].Equals("Model procesora:", StringComparison.OrdinalIgnoreCase) ||
                    s.Contains("Seria procesora", StringComparison.OrdinalIgnoreCase)) continue;
                if (s.Length is < 3 or > 350 || Find(s, @"^(?:stan |układ |cena |raty|dostawa|smart!|filtry|reklama)|zł|https?:").Success) continue;
                if (Find(s, @"\b(?:laptop\w*|ultrabook|notebook|" + Brands + "|" + Families + @"|i[3579]|ryzen)\b").Success ||
                    s.Length >= 10 && j == i - 1 && j > lower && lines[j - 1] == s)
                { title = j; break; }
            }
            if (title < 0) continue;
            string state = "";
            for (int j = i + 1; j < Math.Min(lines.Length, i + 8); j++)
            {
                if (Find(lines[j], @"^(Stan )?(Używan|Now[ey]$|Odnowion|Powystaw|Uszkodzon|Na części|Po zwrocie)").Success && lines[j].Length < 40)
                { state = lines[j]; break; }
                if (Find(lines[j], @"laptop|^\d[\d .,]*zł$").Success) break;
            }
            Add(result, i + 1, lines[title], match.Groups[1].Value, match.Groups[2].Value.ToLowerInvariant() == "zł" ? "PLN" : match.Groups[2].Value,
                state, source, DateOnly.FromDateTime(DateTime.UtcNow));
        }
        if (result.Rows.Count == 0 && result.Errors.Count == 0) result.Errors.Add("Nie znaleziono tytułów z ceną w osobnym wierszu.");
        return result;
    }

    private static string[] Lines(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) > Limit || text.Contains('\0')) throw new FormatException("Wymagany tekst UTF-8 do 1 MiB.");
        return text.TrimStart('\uFEFF').Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static MarketPreview Csv(string text)
    {
        var lines = Lines(text);
        if (lines.Length < 2) throw new FormatException("CSV musi zawierać nagłówek i oferty.");
        var preview = new MarketPreview("CSV", MarketChannel.Csv, [], []);
        using var reader = new TextFieldParser(new StringReader(text.TrimStart('\uFEFF')));
        reader.SetDelimiters(lines[0].Contains(';') ? ";" : ",");
        if (!(reader.ReadFields() ?? []).SequenceEqual(["tytuł", "cena", "waluta", "stan", "źródło", "data"], StringComparer.OrdinalIgnoreCase))
            throw new FormatException("Nagłówek CSV: tytuł;cena;waluta;stan;źródło;data");
        while (!reader.EndOfData)
        {
            int index = (int)reader.LineNumber;
            var fields = reader.ReadFields();
            if (fields?.Length != 6) throw new FormatException($"Wiersz {index}: wymagane 6 kolumn.");
            DateOnly.TryParseExact(fields[5], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date);
            Add(preview, index, fields[0], fields[1], fields[2], fields[3], fields[4], date);
        }
        var sources = preview.Rows.Select(o => o.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return preview with { Source = sources.Length == 1 ? sources[0] : "Wiele źródeł CSV" };
    }

    public static MarketPreview Demo()
    {
        var preview = new MarketPreview("Pokaz", MarketChannel.Synthetic, [], []);
        var random = new Random(33);
        string[] models = ["Dell Latitude i5-8350U","Lenovo ThinkPad i7-10610U","HP EliteBook Ryzen 5 5650U",
            "Acer Nitro i7-12700H RTX 3060","Lenovo Legion Ryzen 7 5800H GTX 1650","Dell Precision i7-11850H Quadro T1000"];
        for (int i = 0; i < 300; i++)
        {
            int model = random.Next(models.Length), ram = 8 << random.Next(3), disk = 256 << random.Next(2);
            int price = i % 73 == 0 ? 9000 : 360 + model * 245 + ram * 12 + disk / 4 + random.Next(-150, 150);
            Add(preview, i, $"{models[model]} {ram}GB {disk}GB SSD 14\" DEMO-{i}", price.ToString(), "PLN",
                "Klasa " + "AABC"[random.Next(4)], preview.Source, DateOnly.FromDateTime(DateTime.UtcNow));
        }
        return preview;
    }
}
