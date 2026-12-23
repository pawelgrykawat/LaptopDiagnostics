using System.Text.Json;
using System.Text.Json.Nodes;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using C = LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.UnitTests;

public class ValuationTests
{
    private static readonly ValuationRuleSet Rules = new(200, 150, 250, 0.25m, default, null);
    private static TrainingPoint[] Sample(int n)
    {
        var random = new Random(733);
        var features = MarketParser.Features("Dell Latitude i5-8350U 16GB", "używany");
        return Enumerable.Range(0, n).Select(i =>
        {
            var x = new double[PricingFeatures.Names.Length];
            x[0] = random.NextDouble() * 4;
            x[1] = random.NextDouble() * 6;
            var log = 7 + 0.35 * x[0] - 0.2 * x[1] + (random.NextDouble() - 0.5) * 0.03;
            return new TrainingPoint(i.ToString(), default, "Test", "Test", (decimal)Math.Exp(log), features, x);
        }).ToArray();
    }

    [Fact]
    public void RecoversKnownSlopesWithNoiseAndRidgeShrinksThem()
    {
        var data = Sample(200);
        var fit = Hedonic.Fit(data, 0.1);
        Assert.InRange(fit.Beta[0] / fit.Scales[0], 0.345, 0.355);
        Assert.InRange(fit.Beta[1] / fit.Scales[1], -0.205, -0.195);
        Assert.InRange(Hedonic.Predict(fit, new double[15]), 6.99, 7.01);
        var strong = Hedonic.Fit(data, 100);
        Assert.True(strong.Beta[0] < fit.Beta[0]);
        Assert.Equal(fit.Intercept, strong.Intercept);
        Assert.Equal(0, fit.Beta[2]);
    }

    [Fact]
    public void SolvesNearlySingularSystem()
    {
        var b = Hedonic.Cholesky(new double[,] { { 1, 1 }, { 1, 1.000000001 } }, [3, 3.000000002]);
        Assert.Equal(1, b[0], 5);
        Assert.Equal(2, b[1], 5);
    }

    [Fact]
    public void ValidationIsRepeatableAndHoldoutsStillIncludeExtremePrices()
    {
        var data = Sample(120);
        data[4] = data[4] with { Price = 500000 };
        var a = Hedonic.Train(data, 180, 2026);
        Assert.Equal(JsonSerializer.Serialize(a), JsonSerializer.Serialize(Hedonic.Train(data, 180, 2026)));
        Assert.Contains("4", a.Outliers);
        Assert.True(a.Metrics.Mae > 3900);
        Assert.True(a.Metrics.MedianError < 3);
        Assert.True(a.Fit.Sigma < 0.03);
    }

    [Fact]
    public void RequiresFiftyBeforeAndAfterFiltering()
    {
        var data = Sample(50);
        Assert.Throws<PricingException>(() => Hedonic.Train(data[..49], 180, 2026));
        Assert.Empty(Hedonic.Train(data, 180, 2026).Outliers);
        data[0] = data[0] with { Price = 100000 };
        Assert.Throws<PricingException>(() => Hedonic.Train(data, 180, 2026));
    }

    private static C.DeviceInventory Machine(string cpu = "Intel(R) Core(TM) i5-8350U CPU @ 1.70GHz", string gpu = "Intel UHD Graphics")
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "report-1.0.json")))!;
        var inv = root["inventory"]!;
        inv["processors"]!["items"]![0]!["name"]!["value"] = cpu;
        inv["graphics"]!["items"]![0]!["name"]!["value"] = gpu;
        inv["device"]!["systemFamily"]!["value"] = "ThinkPad T480";
        inv["memory"]!["moduleTotal"]!["value"]!["bytes"] = "17179869184";
        inv["disks"]!["disks"]!["items"]![0]!["size"]!["value"]!["bytes"] = "512000000000";
        return DeviceHistory.Read(root.ToJsonString()).Inventory;
    }

    [Theory]
    [InlineData("Intel(R) Core(TM) i7-8665U CPU @ 1.90GHz", 3, 8, 0)]
    [InlineData("Intel(R) Core(TM) i3-6100U CPU @ 2.30GHz", 1, 6, 0)]
    [InlineData("Intel(R) Core(TM) i5-8250U CPU @ 1.60GHz", 2, 8, 0)]
    [InlineData("Intel(R) Core(TM) i7-9750H CPU @ 2.60GHz", 3, 9, 1)]
    [InlineData("Intel(R) Core(TM) i5-1035G1 CPU @ 1.00GHz", 2, 10, 0)]
    [InlineData("11th Gen Intel(R) Core(TM) i5-1145G7 @ 2.60GHz", 2, 11, 0)]
    [InlineData("12th Gen Intel(R) Core(TM) i7-1265U", 3, 12, 0)]
    [InlineData("12th Gen Intel(R) Core(TM) i5-1240P", 2, 12, 0)]
    [InlineData("13th Gen Intel(R) Core(TM) i9-13900HX", 4, 13, 1)]
    [InlineData("Intel(R) Core(TM) Ultra 7 155H", 3, 1, 1)]
    [InlineData("Intel(R) Core(TM) 5 120U", 2, 1, 0)]
    [InlineData("AMD Ryzen 5 PRO 4650U with Radeon Graphics", 2, 4, 0)]
    [InlineData("AMD Ryzen 7 6800H with Radeon Graphics", 3, 6, 1)]
    [InlineData("AMD Ryzen 9 7940HS w/ Radeon 780M Graphics", 4, 7, 1)]
    [InlineData("AMD Ryzen 3 5300U with Radeon Graphics", 1, 5, 0)]
    public void RecognizesWmi(string cpu, int level, int generation, int performance)
    {
        var hardware = PricingFeatures.Agent(Machine(cpu));
        Assert.Equal(generation, hardware.Generation);
        var x = PricingFeatures.Vector(hardware, 2026)!;
        Assert.Equal(level, x[0]);
        Assert.Equal(performance, x[2]);
    }

    [Theory]
    [InlineData("Intel Iris Xe Graphics", 0, 0)]
    [InlineData("AMD Radeon Graphics", 0, 0)]
    [InlineData("NVIDIA GeForce MX150", 1, 0)]
    [InlineData("NVIDIA GeForce GT 750M", 1, 0)]
    [InlineData("NVIDIA RTX A2000 Laptop GPU", 0, 1)]
    [InlineData("AMD Radeon RX 6600M", 0, 1)]
    public void SharedAgentAndOfferFeatures(string gpu, int weak, int strong)
    {
        var row = Assert.Single(MarketParser.Paste($"Lenovo ThinkPad T480 i5-8350U 16GB 512GB SSD {gpu}\n1200 zł\nStan Używany", "OLX").Rows);
        var x = PricingFeatures.Vector(PricingFeatures.Agent(Machine(gpu: gpu)), 2026)!;
        Assert.Equal(x, PricingFeatures.Vector(PricingFeatures.Offer(row), 2026));
        Assert.Equal(weak, x[8]);
        Assert.Equal(strong, x[9]);
        Assert.Equal(1, x[10]);
        Assert.Equal(4, x[3]);
        Assert.Equal(1, x[5]);
    }

    [Fact]
    public void LargestInternalDriveWinsOverLargerExternalStorage()
    {
        var inv = Machine();
        var disk = inv.Disks.Disks.Items.Single();
        var small = disk with { Size = C.HardwareReading<C.MemoryCapacity>.Ok("Test", new(256000000000)) };
        var usb = disk with
        {
            BusType = C.HardwareReading<int>.Ok("Test", 7),
            Size = C.HardwareReading<C.MemoryCapacity>.Ok("Test", new(1000000000000))
        };
        var list = inv.Disks.Disks with { Items = [small, usb, disk] };
        var mapped = PricingFeatures.Agent(inv with { Disks = inv.Disks with { Disks = list } });
        Assert.Equal(512, mapped.DiskGB);
    }

    [Fact]
    public void DiskOptionalButCpuAndRamRequired()
    {
        var f = MarketParser.Features("MacBook M2 16GB", "klasa A");
        var x = PricingFeatures.Vector(f, 2026)!;
        Assert.Equal(1, x[7]);
        Assert.Equal(1, x[11]);
        Assert.Equal(1, x[12]);
        Assert.Null(PricingFeatures.Vector(f with { RamGB = null }, 2026));
        Assert.Null(PricingFeatures.Vector(f with { CpuLine = null }, 2026));
        Assert.Null(PricingFeatures.Vector(f with { Generation = null, EstimatedYear = null }, 2026));
    }

    private static TechnicalAssessment Assessment(TechnicalGrade grade, params Finding[] findings) =>
        new(Guid.NewGuid(), "1.0", grade, default, new(findings, [], [], [], "nie oceniono"));

    [Fact]
    public void DiskWithThreeFindingsOnlyCostsOneReplacement()
    {
        var a = AssessmentRuleSet.Evaluate(new(Guid.NewGuid(),
            [new(true, 2, new(1, 85, 0), null), new(true, 0, null, 80)], [], [], 0, []), [], default);
        var r = ValuationCalculator.Repairs(a, Rules, [512, 1000]);
        Assert.Equal(1, r.Kt);
        Assert.Equal([150m, 250m], r.Costs.Select(t => t.Amount));
        Assert.Throws<PricingException>(() => ValuationCalculator.Repairs(a, Rules, [null, 1000]));
    }

    [Fact]
    public void UnpricedDamageAndPartsAreExplicit()
    {
        var d = Assessment(TechnicalGrade.D, new Finding("OTHER", Impact.D, "Other", "", "", "", ""));
        Assert.Contains("orientacyjna", ValuationCalculator.Repairs(d, Rules, []).Variant);
        var e = ValuationCalculator.Repairs(Assessment(TechnicalGrade.E, Battery), Rules, []);
        Assert.Equal("Na części", e.Variant);
        Assert.Equal(0.25m, e.Kt);
        Assert.Empty(e.Costs);
    }

    private static readonly Finding Battery = new("BATTERY-HEALTH", Impact.C, "Bateria 1 · WMI", "Kondycja", "52", "< 60", "%");

    [Fact]
    public void ExplainsPriceWidensIntervalAndChargesBatteryOnlyOnce()
    {
        var inv = Machine();
        var f = PricingFeatures.Agent(inv);
        var x = PricingFeatures.Vector(f, 2026)!;
        var means = x.ToArray();
        means[0]--;
        var beta = new double[x.Length];
        beta[0] = Math.Log(1.2);
        var fit = new Regression(Math.Log(1000), means, x.Select(_ => 1d).ToArray(), beta, means, x, 0.1, 1);
        var rows = Sample(6).Select((p, i) => p with { Features = f, X = x, Price = i == 5 ? 9900 : 1200, Correction = i == 0 }).ToArray();
        var model = new ModelSnapshot(PricingFeatures.Names, fit, new(1, 1, 1, 1, 1), rows, [], 180, 2026, "test");
        var a = Assessment(TechnicalGrade.C, Battery, new("POWER", Impact.Warning, "CPU", "Tryb", "", "", ""));
        Estimate Quote(ModelSnapshot m, decimal cost = 200) => ValuationCalculator.Calculate(m, inv, [], a, Rules with { Battery = cost });
        var v = Quote(model);
        Assert.Equal(1200, v.ModelPrice);
        Assert.Equal(v.ModelPrice, v.BasePrice + v.Contributions.Sum(c => c.Amount));
        Assert.Equal(1000, v.Price);
        Assert.Equal(1, v.Kt);
        Assert.Equal(5, v.Comparables.Length);
        Assert.Equal(1200m, v.ComparableMedian);
        var large = model with { Sample = Sample(100).Select(p => p with { Features=f, X=x }).ToArray() };
        Assert.Equal("Średnia", Quote(large).Confidence);
        Assert.Contains("stan wizualny nie oceniony", Quote(large).Warnings);
        var inspected = new VisualAssessment(a.ReportId, 1, Guid.NewGuid(), default, null,
            Enum.GetValues<VisualPart>().Select(p=>new VisualAssessmentItem(p,Damage.None,null)).ToArray(),
            false,false,false,false);
        Assert.Equal("Wysoka", ValuationCalculator.Calculate(large,inv,[],inspected.Apply(a),Rules,inspected).Confidence);
        var two = Quote(model with { Sample = rows[..3] });
        Assert.Equal("Niska", two.Confidence);
        Assert.Contains(two.Warnings, w => w.Contains("Mniej niż trzy"));
        var three = Quote(model with { Sample = rows[..4] });
        Assert.Equal("Średnia", three.Confidence);
        Assert.DoesNotContain(three.Warnings, w => w.Contains("Mniej niż trzy"));
        var incompatible = x.ToArray();
        incompatible[9] = 1;
        Assert.Empty(Quote(model with { Sample = [rows[1] with { X = incompatible }] }).Comparables);
        Assert.True(v.Comparables.Last().OutsideIqr);
        Assert.Contains(v.Warnings, w => w.Contains("Tryb"));
        Assert.Equal(Math.Round((decimal)(1200 * Math.Exp(-0.12816)), 2) - 200, v.Lower);
        var outside = Quote(model with { Fit = fit with { Max = means } });
        Assert.True(outside.Upper > v.Upper && outside.Lower < v.Lower);
        Assert.Equal("Niska", outside.Confidence);
        Assert.Equal(0, Quote(model, 2000).Price);
    }
}
