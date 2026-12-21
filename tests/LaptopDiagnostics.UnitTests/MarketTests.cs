using LaptopDiagnostics.Application;
using Xunit;

namespace LaptopDiagnostics.UnitTests;

public class MarketTests
{
    [Fact]
    public void TwentyManuallyLabelledOffers()
    {
        var input = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "market.txt"));
        var result = MarketParser.Paste(input, "Inne");
        Assert.Empty(result.Errors);
        (decimal Price, string Brand, string? Family, string? Cpu, int? Gen, int? Ram, int? Disk, string? Type, decimal? Size, string? Gpu, string? State)[] expected =
        [
            (1127,"Dell","Latitude","i5",10,16,256,"NVMe",13.3m,null,"używany"),
            (975,"Lenovo","ThinkPad","Ryzen 5",null,16,256,null,14,null,"używany"),
            (749,"Lenovo","ThinkPad","i5",null,8,256,null,14,null,"używany"),
            (1548,"Dell","Latitude","i5",null,16,null,"SSD",null,null,"używany"),
            (1109,"Dell","Latitude","i5",11,16,256,"SSD",null,null,"używany"),
            (1159,"Dell","Latitude",null,null,16,512,null,14,null,"używany"),
            (899,"Dell","Latitude","i7",8,8,256,"SSD",14,null,"A"),
            (849,"Dell","Latitude","i7",11,16,512,null,13,null,"używany"),
            (999,"Dell","Latitude","i3",11,16,256,null,15.6m,null,"używany"),
            (2040,"Dell","Latitude","i7",null,32,256,null,14,null,"używany"),
            (699,"HP","EliteBook","i7",6,8,240,"SSD",null,null,"używany"),
            (220,"Asus",null,null,null,null,null,null,11.6m,null,"używany"),
            (2700,"HP","Victus","Ryzen 7",5,16,512,null,null,"RTX3060","używany"),
            (690,"Acer","Aspire",null,null,null,null,"NVMe",null,null,"używany"),
            (90,"Asus",null,null,null,null,null,null,null,null,null),
            (500,"HP",null,"i3",null,16,null,null,null,null,"używany"),
            (2349,"Dell","Latitude","i5",13,16,256,"SSD",14,null,"A"),
            (3769,"Dell","Latitude","i7",12,16,2000,"SSD",15.6m,null,"A"),
            (1659,"HP","EliteBook","i5",8,32,512,"SSD",14,null,"A"),
            (2649,"Dell","Latitude","i5",11,32,1000,"SSD",14,null,"A")
        ];
        Assert.Equal(expected.Length, result.Rows.Count);
        Assert.Equal(90m, Assert.Single(result.Rows, o => o.Excluded).Price);
        for (int i = 0; i < expected.Length; i++)
        {
            var o = result.Rows[i];
            var f = o.Features;
            Assert.Equal(expected[i], (o.Price, f.Brand, f.Family, f.CpuLine, f.Generation, f.RamGB, f.DiskGB, f.Storage, f.Screen, f.Gpu, f.Condition));
        }
    }

    [Theory]
    [InlineData("1 899,00 zł")]
    [InlineData("1.899 zł")]
    [InlineData("1899 zł")]
    [InlineData("1\u00a0899 PLN")]
    public void PricesAndNoise(string price)
    {
        var result = MarketParser.Paste($"Filtry\nLaptop HP ProBook\nLaptop HP ProBook\nSmart!\n{price}\n1950 zł z dostawą\n123 zł x 12 rat\nStan Używany\nCena nowego:\n4999 zł", "Allegro");
        Assert.Equal(1899, Assert.Single(result.Rows).Price);
    }

    [Theory]
    [InlineData("Core i5-8350U", "i5", 8, "U")]
    [InlineData("Core i9-14900HX", "i9", 14, "HX")]
    [InlineData("Core Ultra 7 155H", "Ultra 7", 1, "H")]
    [InlineData("Core Ultra 5 225U", "Ultra 5", 2, "U")]
    [InlineData("Ryzen 5 PRO 5650U", "Ryzen 5", 5, "U")]
    [InlineData("Ryzen 7 7840HS", "Ryzen 7", 7, "HS")]
    [InlineData("Apple M2", "M2", 2, null)]
    [InlineData("Apple M4", "M4", 4, null)]
    [InlineData("Intel Celeron N4000", "Celeron", null, null)]
    [InlineData("Pentium Gold", "Pentium", null, null)]
    [InlineData("Laptop bez informacji", null, null, null)]
    public void Cpu(string title, string? line, int? gen, string? suffix)
    {
        var f = MarketParser.Features(title, "");
        Assert.Equal(line, f.CpuLine);
        Assert.Equal(gen, f.Generation);
        Assert.Equal(suffix, f.Suffix);
        Assert.Equal(gen.HasValue, f.EstimatedYear.HasValue);
        if (line == null) Assert.Contains("procesor", f.Missing);
    }

    [Theory]
    [InlineData("RTX 3060", "SSD")]
    [InlineData("GTX 1650", "HDD")]
    [InlineData("Radeon RX 6600M", "NVMe")]
    [InlineData("Quadro T1000", "eMMC")]
    [InlineData("MX250", "SSD")]
    public void Graphics(string gpu, string type)
    {
        var f = MarketParser.Features($"Laptop 8GB 512GB {type} {gpu}", "");
        Assert.True(f.Dedicated);
        Assert.Equal(type, f.Storage);
        Assert.Equal(gpu.ToUpperInvariant(), f.Gpu);
        Assert.Equal(8, f.RamGB);
        Assert.Equal(512, f.DiskGB);
    }

    [Theory]
    [InlineData("uszkodzony")]
    [InlineData("na części")]
    [InlineData("bez dysku")]
    [InlineData("bez RAM")]
    [InlineData("bez zasilacza")]
    [InlineData("blokada BIOS")]
    [InlineData("blokada konta")]
    [InlineData("zestaw 3 sztuki")]
    [InlineData("nowy")]
    public void Exclusions(string flag) => Assert.NotEmpty(MarketParser.Features("Laptop Dell " + flag, "").Exclusions);

    [Fact]
    public void ModelNumberIsNotAnOfferQuantity()
    {
        var features = MarketParser.Features("Dell Latitude 7410 laptop jak nowy", "");
        Assert.Empty(features.Exclusions);
        Assert.Equal("używany", features.Condition);
        Assert.Contains("Wiele sztuk", MarketParser.Features("Zestaw 2 laptopy HP", "").Exclusions);
    }

    [Fact]
    public void AdvertisingPriceDoesNotReusePreviousTitle()
    {
        var result = MarketParser.Paste("Lenovo ThinkPad T14\n975 zł\nSmart!\nLenovo ThinkPad T14\n985 zł z dostawą\ndostawa pon.\nMysz optyczna USB\n25 zł", "Allegro");
        Assert.Equal(975, Assert.Single(result.Rows).Price);
    }

    [Fact]
    public void CsvPriceHistoryAndWindow()
    {
        var p = MarketParser.Csv("tytuł;cena;waluta;stan;źródło;data\n\"Laptop; ASUS\";999;PLN;A;OLX;2025-01-01\nLaptop Dell;20;EUR;B;OLX;2025-01-01");
        Assert.Single(p.Errors);
        var row = Assert.Single(p.Rows);
        Assert.True(MarketParser.Duplicate(row, row.Fingerprint, row.Observed.AddDays(30)));
        Assert.False(MarketParser.Duplicate(row, row.Fingerprint, row.Observed.AddDays(31)));
        var changed = Assert.Single(MarketParser.Paste("laptop;   asus\n990 zł", "OLX").Rows);
        Assert.Equal(row.OfferKey, changed.OfferKey);
        Assert.NotEqual(row.Fingerprint, changed.Fingerprint);
        Assert.Throws<FormatException>(() => MarketParser.Csv("x;y\nz;1"));
        Assert.Throws<FormatException>(() => MarketParser.Paste(new string('a', MarketParser.Limit + 1), "Inne"));
    }
}
