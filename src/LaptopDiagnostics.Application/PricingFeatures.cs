using LaptopDiagnostics.Domain;
using C = LaptopDiagnostics.Contracts;
using System.Text.RegularExpressions;

namespace LaptopDiagnostics.Application;

public static class PricingFeatures
{
    public static readonly string[] Names = ["Poziom CPU","Wiek CPU (lata)","CPU H/HX/HS",
        "RAM ×2","Dysk ×2","SSD","HDD","Brak pojemności dysku","GPU słaba","GPU wydajna",
        "Seria biznesowa","Apple","Stan A","Stan B","Stan C"];
    private static readonly string[] Business = ["ThinkPad", "Latitude", "Precision", "EliteBook", "ZBook", "ProBook", "TravelMate P"];

    public static int? Level(string? line) => line switch
    {
        "Celeron" or "Pentium" or "Athlon" or "M1" or "M2" or "M3" or "M4" => 0,
        "i3" or "Ryzen 3" or "Core 3" => 1,
        "i5" or "Ryzen 5" or "Core 5" or "Ultra 5" => 2,
        "i7" or "Ryzen 7" or "Core 7" or "Ultra 7" => 3,
        "i9" or "Ryzen 9" or "Core 9" or "Ultra 9" => 4,
        _ => null
    };

    private static int Graphics(string? name)
    {
        if (string.IsNullOrEmpty(name)) return 0;
        if (Regex.IsMatch(name, @"\b(RTX|GTX|RX\s*\d|Quadro)", RegexOptions.IgnoreCase)) return 2;
        return Regex.IsMatch(name, @"\b(MX\s*\d|GeForce\s+(GT\s*)?\d|Radeon\s+(Pro|R\d\s+M)|NVIDIA\s+GT\s*\d)", RegexOptions.IgnoreCase) ? 1 : 0;
    }

    public static double[]? Vector(MarketFeatures f, int year)
    {
        if (Level(f.CpuLine) is not int level || MarketParser.YearFor(f) is not int release || f.RamGB is not > 0) return null;
        var gpu = Graphics(f.Gpu);
        return [level,Math.Max(0,year-release),f.Suffix is "H" or "HX" or "HS" or "HK" or "HQ" ? 1:0,
            Math.Log2(f.RamGB.Value), f.DiskGB>0 ? Math.Log2(f.DiskGB.Value/512d):0,
            f.Storage is "SSD" or "NVMe" ? 1:0, f.Storage=="HDD"?1:0, f.DiskGB>0?0:1,
            gpu==1?1:0,gpu==2?1:0,Business.Contains(f.Family,StringComparer.OrdinalIgnoreCase)?1:0,
            f.Brand=="Apple" || f.CpuBrand=="Apple"?1:0,
            f.Condition=="A"?1:0,f.Condition=="B"?1:0,f.Condition=="C"?1:0];
    }

    public static MarketFeatures Offer(MarketObservation offer)
    {
        // Re-read titles so that 1.0 batches benefit from the same CPU recognition as WMI.
        var f = offer.Features;
        var parsed = MarketParser.Features(offer.Title, "");
        return f with
        {
            CpuLine = parsed.CpuLine ?? f.CpuLine,
            CpuBrand = parsed.CpuBrand ?? f.CpuBrand,
            Generation = parsed.Generation ?? f.Generation,
            Suffix = parsed.Suffix ?? f.Suffix,
            EstimatedYear = parsed.EstimatedYear ?? f.EstimatedYear,
            Family = Family(offer.Title) ?? f.Family,
            Gpu = parsed.Gpu ?? f.Gpu
        };
    }

    private static string? Family(string text) => Business.FirstOrDefault(b => text.Contains(b, StringComparison.OrdinalIgnoreCase));
    private static T? Read<T>(C.HardwareReading<T>? reading) where T : class =>
        reading is { Status: C.ReadingStatus.Ok, Quality: C.ReadingQuality.Normal } ? reading.Value : null;

    public static int? Capacity(C.PhysicalDisk disk) => Read(disk.Size) is { Bytes: > 0 } size ?
        (int)Math.Min(int.MaxValue, Math.Round(size.Bytes / 1e9)) : null;

    public static MarketFeatures Agent(C.DeviceInventory inventory)
    {
        var device = inventory.Device;
        string model = $"{Read(device.Manufacturer)} {Read(device.Model)} {Read(device.SystemFamily)}";
        var machine = MarketParser.Features(model, "");
        var cpu = MarketParser.Features(Read(inventory.Processors.Items.FirstOrDefault()?.Name) ?? "", "");
        var ram = Read(inventory.Memory.ModuleTotal);
        var disk = inventory.Disks.Disks.Items.Where(AssessmentMapping.Internal).OrderByDescending(Capacity).FirstOrDefault();
        // Heuristic: use only physical adapters with evidence in their name or processor.
        // Vendor alone cannot distinguish an integrated Radeon from a dedicated GPU.
        var gpu = inventory.Graphics.Items.Where(g => g.Kind == C.GraphicsAdapterKind.Physical)
            .SelectMany(g => new[] { Read(g.Name), Read(g.VideoProcessor), $"{Read(g.AdapterCompatibility)} {Read(g.Name)}" })
            .Where(n => Graphics(n) > 0)
            .OrderByDescending(Graphics).FirstOrDefault();
        return new(machine.Brand ?? Read(device.Manufacturer), Family(model) ?? machine.Family,
            cpu.CpuBrand, cpu.CpuLine, cpu.Generation, cpu.Suffix, cpu.EstimatedYear,
            ram == null ? null : (int)Math.Round(ram.Bytes / 1073741824d), disk == null ? null : Capacity(disk),
            disk?.MediaType.Quality == C.ReadingQuality.Normal && disk.MediaType.TryGetValue(out int type) ? type switch { 4 => "SSD", 3 => "HDD", _ => null } : null,
            gpu, gpu != null, null, "używany", 0, [], [], []);
    }
}
