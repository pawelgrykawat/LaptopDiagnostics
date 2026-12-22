using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LaptopDiagnostics.Domain;

namespace LaptopDiagnostics.Application;

public sealed record MarketPreview(string Source, MarketChannel Channel, List<MarketObservation> Rows, List<string> Errors);

public static partial class MarketParser
{
    public const string Version = "1.1";
    public static bool Duplicate(MarketObservation offer, string fingerprint, DateOnly date) =>
        offer.Fingerprint == fingerprint && Math.Abs(offer.Observed.DayNumber - date.DayNumber) <= 30;
    public const int Limit = 1024 * 1024;
    public static readonly string[] Sources = ["Allegro", "OLX", "Sklep internetowy", "Inne"];
    // Heurystyka do walidacji. Przybliżone roczniki rodzin, nie konkretnego SKU.
    // Punkty odniesienia do weryfikacji: Intel ARK (ark.intel.com, Launch Date),
    // AMD Ryzen Processor Specifications (amd.com, Launch Date), Apple Newsroom (apple.com/newsroom).
    private static readonly int[] Intel = [0, 2009, 2011, 2012, 2013, 2014, 2015, 2016, 2017, 2018, 2019, 2020, 2021, 2022, 2023];
    private static readonly int[] Ryzen = [0, 2017, 2018, 2019, 2020, 2021, 2022, 2023, 2024, 2024];
    private static readonly int[] Apple = [0, 2020, 2022, 2023, 2024];
    private const string Brands = "Dell|HP|Lenovo|Apple|Acer|Asus|MSI|Huawei|Samsung|Toshiba|Fujitsu|Microsoft|Sony|LG|Gigabyte";
    private const string Families = "Latitude|Precision|Inspiron|Vostro|XPS|ThinkPad|ThinkBook|IdeaPad|Legion|Yoga|EliteBook|ProBook|ZBook|Victus|Pavilion|Omen|Nitro|Aspire|Swift|MacBook|ZenBook|VivoBook|ROG|Surface|Vaio";
    private static readonly (string Pattern, string Flag)[] Flags =
    [
        (@"\buszkodzon\w*|do naprawy|niesprawn\w*", "Uszkodzony"), (@"na cz[ęe][śs]ci","Na części"),
        (@"bez (?:dysku|ssd|hdd)|brak dysku","Bez dysku"), (@"bez (?:pamięci|ram)|brak ram","Bez RAM"),
        (@"bez (?:zasilacza|ładowarki)|brak zasilacza","Bez zasilacza"),
        (@"blokad\w* (?:bios|konta|icloud)|(?:bios|icloud) (?:lock|zablokowany)|hasło bios","Blokada BIOS/konta"),
        (@"\b(?:[2-9]|\d{2,})\s*(?:szt|laptopy|laptopów)|\b[2-9]\s*x\s*laptop","Wiele sztuk")
    ];
    private static Match Find(string text, string pattern) => Regex.Match(text, pattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static string? Token(string text, string words) => words.Split('|').FirstOrDefault(w =>
        Find(text, @"\b" + w + @"(?![a-z])").Success);
    private static string Clean(string s) => Regex.Replace(s.Trim(), @"\s+", " ");
    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    private static int? Num(string value) => int.TryParse(value, out int n) ? n : null;

    public static MarketFeatures Features(string title, string state)
    {
        string? family = Token(title, Families);
        string? brand = Token(title, Brands) ?? family switch
        {
            "MacBook" => "Apple",
            "Latitude" or "Precision" => "Dell",
            "ThinkPad" or "ThinkBook" or "IdeaPad" => "Lenovo",
            "EliteBook" or "ProBook" => "HP",
            _ => null
        };
        string? cpu = null, line = null, suffix = null;
        int? generation = null, year = null;
        var ultra = Find(title, @"\bUltra\s*([3579])(?:[ -]+([12])\d{2}([a-z]{1,2})?)?");
        var core = Find(title, @"\bi([3579])(?:[\s-]*(1[0-4]\d{3}|\d{4})(?!\d)([a-z]{1,2})?(?:(?<=G)\d)?|[\s-]*(\d{1,2})[\s-]*(?:gen|th))?(?!\d)");
        var amd = Find(title, @"\b(?:Ryzen[ -]*|R)([3579])(?:[ -]+(?:PRO[ -]+)?([1-9])\d{3}([a-z]{1,2})?)?");
        var modern = Find(title, @"\bCore(?:\(TM\))?\s+([3579])\s+([12])\d{2}([a-z]{1,2})\b");
        var mac = Find(title, @"\bM([1-4])\b");
        var basic = Token(title, "Celeron|Pentium|Athlon");
        if (ultra.Success || core.Success || amd.Success)
        {
            var m = ultra.Success ? ultra : core.Success ? core : amd;
            cpu = m == amd ? "AMD" : "Intel";
            line = (m == amd ? "Ryzen " : m == ultra ? "Ultra " : "i") + m.Groups[1].Value;
            var digits = m.Groups[2].Value;
            generation = m != core ? Num(digits) : digits.Length switch
            {
                // Mobile exceptions seen in samples: 1145G7, 1265U and 1345U.
                4 when Find(digits + m.Groups[3].Value, @"^(?:1[01]\d\dG|1[234]\d\d[UP])$").Success => Num(digits[..2]),
                4 => Num(digits[..1]),
                5 => Num(digits[..2]),
                _ => Num(m.Groups[4].Value)
            };
            if (m.Groups[3].Success && !Find(m.Groups[3].Value, "^(GB|TB)$").Success) suffix = m.Groups[3].Value.ToUpperInvariant();
            if (generation is > 0 and <= 14)
                year = m == amd ? Ryzen[generation.Value] : m == ultra ? 2022 + generation : Intel[generation.Value];
            else generation = null;
        }
        else if (modern.Success)
        {
            cpu = "Intel";
            line = "Core " + modern.Groups[1].Value;
            generation = Num(modern.Groups[2].Value);
            suffix = modern.Groups[3].Value.ToUpperInvariant();
            year = 2023 + generation;
        }
        else if (basic != null) { cpu = basic == "Athlon" ? "AMD" : "Intel"; line = basic; }
        else if (mac.Success) { cpu = "Apple"; line = mac.Value.ToUpperInvariant(); generation = Num(mac.Groups[1].Value); year = Apple[generation!.Value]; }

        var pair = Find(title, @"\b(4|6|8|12|16|20|24|32|40|48|64|96|128)\s*(?:GB)?\s*/\s*(\d{1,4})\s*(TB|GB)?");
        var ramMatch = Find(title, @"\b(4|6|8|12|16|20|24|32|40|48|64|96|128)\s*GB(?!\s*(?:SSD|HDD|NVMe|eMMC))");
        int? ram = Num((pair.Success ? pair : ramMatch).Groups[1].Value);
        int? disk = null;
        foreach (Match d in Regex.Matches(title, @"\b(\d{1,4})\s*(TB|GB|(?=SSD|HDD|NVMe|eMMC))", RegexOptions.IgnoreCase))
        {
            int amount = int.Parse(d.Groups[1].Value);
            if (d.Groups[2].Value.Equals("TB", StringComparison.OrdinalIgnoreCase)) { disk = amount * 1000; break; }
            if (amount >= 120 || amount >= 32 && Find(title[d.Index..], @"^\d+\s*(GB)?\s*(SSD|HDD|NVMe|eMMC)").Success)
                disk = amount;
        }
        if (pair.Success) disk = Num(pair.Groups[2].Value) * (pair.Groups[3].Value.Equals("TB", StringComparison.OrdinalIgnoreCase) ? 1000 : 1);
        var type = Token(title, "NVMe|SSD|HDD|eMMC");
        var gpu = Find(title, @"\b(?:(?:RTX\s*A?|GTX|(?:Radeon\s*)?RX|MX|GeForce\s+(?:GT\s*)?)\s*\d{2,4}(?:\s*Ti|M)?|Quadro(?:\s*[A-Z]?\d{3,4}M?)?)\b");
        string? graphics = gpu.Success ? gpu.Value.ToUpperInvariant() : null;
        var screen = Find(title, "\\b(1[0-9](?:[.,]\\d)?)\\s*(?:\"|”|cali|inch)");
        decimal? size = screen.Success ? decimal.Parse(screen.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) : null;
        var text = title + " " + state;
        var grade = Find(text, @"\bklas[ay]?\s*([ABC])\b|(?:^|\s)([ABC])[-+]?\s*$");
        if (!grade.Success) grade = Find(title, @"\s([ABC])[-+]\s*$");
        bool fresh = Find(text, @"(?<!jak )\bnow[aye]\b").Success;
        string? condition = fresh ? "nowy" : grade.Success ? (grade.Groups[1].Value + grade.Groups[2].Value).ToUpperInvariant()
            : Find(text, @"używan|uzywan|poleasing|powystaw|odnowion|po zwrocie|jak nowy").Success ? "używany" : null;
        var exclusions = Flags.Where(f => Find(text, f.Pattern).Success).Select(f => f.Flag).ToList();
        if (fresh) exclusions.Add("Nowy");
        var fields = new Dictionary<string, object?>
        {
            ["producent"] = brand,
            ["seria"] = family,
            ["procesor"] = line,
            ["generacja"] = generation,
            ["RAM"] = ram,
            ["dysk"] = disk,
            ["typ dysku"] = type,
            ["GPU"] = graphics,
            ["przekątna"] = size,
            ["stan"] = condition
        };
        string[] missing = fields.Where(x => x.Value == null).Select(x => x.Key).ToArray();
        var warnings = missing.Select(x => "Brak: " + x).ToList();
        if (graphics?.StartsWith("MX") == true) warnings.Add("Słaba grafika dedykowana MX");
        return new(brand, family, cpu, line, generation, suffix, year, ram, disk, type, graphics, graphics != null ? true : null,
            size, condition, 100 - missing.Length * 10, missing, exclusions.ToArray(), warnings.ToArray());
    }

    public static int? YearFor(MarketFeatures f)
    {
        if (f.EstimatedYear.HasValue) return f.EstimatedYear;
        if (f.Generation is not > 0) return null;
        int n = f.Generation.Value;
        if (f.CpuLine?.StartsWith("Ultra") == true) return n <= 2 ? 2022 + n : null;
        if (f.CpuLine?.StartsWith("Core ") == true) return n <= 2 ? 2023 + n : null;
        var years = f.CpuBrand switch { "AMD" => Ryzen, "Apple" => Apple, _ => Intel };
        return n < years.Length ? years[n] : null;
    }
}
