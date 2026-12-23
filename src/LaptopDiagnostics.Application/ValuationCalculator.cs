using LaptopDiagnostics.Domain;
using C = LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Application;

public static class ValuationCalculator
{
    private static decimal Money(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) > 999999999999d)
            throw new PricingException("Wynik poza zakresem modelu. Zweryfikuj dane.");
        return Math.Round((decimal)value, 2);
    }

    public static (decimal Kt, string Variant, Adjustment[] Costs) Repairs(TechnicalAssessment assessment,
        ValuationRuleSet rules, int?[] capacities)
    {
        if (assessment.Grade == TechnicalGrade.E)
            return (rules.PartsFactor, "Na części", []);
        var costs = new List<Adjustment>();
        bool other = false;
        var relevant = assessment.Details.Findings.Where(f => !f.RuleId.StartsWith("VISUAL-")).Where(f => f.Impact is Impact.C or Impact.D);
        foreach (var group in relevant.GroupBy(f => f.Source.Split(" · ")[0]))
        {
            var evidence = string.Join(", ", group.Select(f => $"{f.RuleId} ({f.Value}{f.Unit})"));
            if (group.Any(f => f.RuleId == "BATTERY-HEALTH"))
                costs.Add(new("Wymiana baterii poniżej 60%", group.Key + " · " + evidence, rules.Battery));
            else if (group.Any(f => f.RuleId == "DISK-WEAR" || f.RuleId.StartsWith("DISK-") && f.Impact == Impact.D))
            {
                if (!int.TryParse(group.Key.Split(' ').Last(), out int n) || n < 1 ||
                    n > capacities.Length || capacities[n - 1] is not int gb)
                    throw new PricingException("Brak pojemności dysku wymagającego wymiany. Nie można ustalić kosztu.");
                costs.Add(new($"Wymiana dysku {gb} GB", group.Key + " · " + evidence, gb <= 512 ? rules.SmallDrive : rules.LargeDrive));
            }
            else if (group.Any(f => f.Impact == Impact.D)) other = true;
        }
        return (1, other ? "Wymaga naprawy — orientacyjna" : "Standardowa", costs.ToArray());
    }

    public static (double Factor, bool Outside) Extrapolation(Regression fit, double[] x)
    {
        double excursion = 0;
        for (int i = 0; i < x.Length; i++)
            excursion = Math.Max(excursion, Math.Max(fit.Min[i] - x[i], x[i] - fit.Max[i]) / fit.Scales[i]);
        return (excursion > 0 ? 1.25 + excursion / 2 : 1, excursion > 0);
    }

    public static (decimal Kv, VisualDiscount[] Discounts, Adjustment[] Costs) VisualCorrections(
        VisualAssessment? visual, ValuationRuleSet rules, Adjustment[] repairs)
    {
        if (visual == null) return (1, [], repairs);
        var rates = rules.Visual!;
        var cuts = visual.Items.Where(i => !visual.Critical(i.Part)).Select(i => new VisualDiscount(
            VisualAssessment.Label(i.Part), i.Rating switch
            {
                Damage.Minor => rates.Minor,
                Damage.Visible => rates.Visible,
                Damage.Severe => rates.Severe,
                _ => 0
            })).Where(d => d.Percent > 0).ToArray();
        var costs = repairs.ToList();
        string source = $"Oględziny nr {visual.Version} · wprowadzone ręcznie";
        if (visual.Cracked) costs.Add(new("Pęknięta matryca", source, rates.Screen));
        if (visual.BrokenHinge) costs.Add(new("Uszkodzony zawias", source, rates.Hinge));
        if (visual.MissingCharger) costs.Add(new("Brak zasilacza", source, rates.Charger));
        if (visual.Swollen)
        {
            int index = costs.FindIndex(c => c.Source.Contains("BATTERY-HEALTH"));
            if (index < 0) costs.Add(new("Spuchnięta bateria", source, rules.Battery));
            else costs[index] = costs[index] with { Source = costs[index].Source + " · " + source + " · spuchnięta bateria" };
        }
        return (1 - Math.Min(rates.Limit, cuts.Sum(d => d.Percent)) / 100, cuts, costs.ToArray());
    }

    public static Estimate Calculate(ModelSnapshot model, C.DeviceInventory inventory, int?[] capacities,
        TechnicalAssessment assessment, ValuationRuleSet rules, VisualAssessment? visual = null)
    {
        var f = PricingFeatures.Agent(inventory);
        var x = PricingFeatures.Vector(f, model.ReferenceYear)
            ?? throw new PricingException("Nie można wycenić. Sprawdź linię i rocznik procesora oraz sumę modułów RAM.");
        var fit = model.Fit;
        var log = Hedonic.Predict(fit, x);
        var predicted = Money(Math.Exp(log));
        var baseline = Money(Math.Exp(fit.Intercept));
        // Integrate exp along the straight path from the mean profile to this configuration.
        double multiplier = Math.Abs(log - fit.Intercept) < 1e-9 ? Math.Exp(fit.Intercept)
            : (Math.Exp(log) - Math.Exp(fit.Intercept)) / (log - fit.Intercept);
        var contributions = x.Select((v, i) => new Contribution(model.Names[i],
            Money(multiplier * fit.Beta[i] * (v - fit.Means[i]) / fit.Scales[i]))).ToArray();
        int largest = Array.FindIndex(contributions, c => Math.Abs(c.Amount) == contributions.Max(t => Math.Abs(t.Amount)));
        contributions[largest] = contributions[largest] with
        { Amount = contributions[largest].Amount + predicted - baseline - contributions.Sum(c => c.Amount) };

        var (kt, variant, repairs) = Repairs(assessment, rules, capacities);
        var (kv, discounts, costs) = VisualCorrections(assessment.Grade == TechnicalGrade.E ? null : visual, rules, repairs);
        decimal Adjust(decimal price) => Math.Round(Math.Max(0, price * kv * kt - costs.Sum(c => c.Amount)), 2);
        var (factor, outside) = Extrapolation(fit, x);
        double width = 1.2816 * fit.Sigma * factor;
        var warnings = assessment.Details.Findings.Where(t => t.Impact == Impact.Warning)
            .Select(t => $"{t.Description} · {t.Value}{t.Unit} ({t.Source})").ToList();
        warnings.AddRange(assessment.Details.Missing);
        if (visual?.Assessed != true) warnings.Add("stan wizualny nie oceniony");
        if (visual?.Swollen == true) warnings.Add(VisualAssessment.Safety);
        if (assessment.Grade == TechnicalGrade.E)
            warnings.AddRange(assessment.Details.Findings.Where(t => t.Impact == Impact.E)
                .Select(t => $"Klasa E · {t.Description} ({t.Source}, {t.RuleId}). Zastosowano wyłącznie mnożnik na części."));
        if (outside) warnings.Add("Ekstrapolacja poza zakresem cech. Przedział poszerzony.");
        if (f.DiskGB == null) warnings.Add("Brak informacji o pojemności dysku wewnętrznego.");
        var comparable = Similar(model, x, f);
        bool poorFit = model.Metrics.Mape > 25 || model.Metrics.PriceR2 is null or <= 0;
        if (poorFit) warnings.Add("Walidacja wskazuje duży błąd lub brak przewagi nad średnią ceną.");
        if (comparable.Length < 3) warnings.Add("Mniej niż trzy podobne niezależne oferty.");
        if (variant != "Standardowa") warnings.Add(variant);
        var confidence = outside || comparable.Length < 3 || poorFit ||
            assessment.Details.Missing.Count > 0 || variant != "Standardowa" || f.DiskGB == null ? "Niska"
            : model.Metrics.Mape <= 15 && comparable.Length == 5 && model.Sample.Length - model.Outliers.Length >= 100
                && visual?.Assessed == true ? "Wysoka" : "Średnia";
        return new(f, baseline, predicted, Adjust(predicted), Adjust(Money(Math.Exp(log - width))),
            Adjust(Money(Math.Exp(log + width))), confidence, variant, kv, kt, contributions, costs, comparable,
            comparable.Length == 0 ? null : Money(Hedonic.Quantile(comparable.Select(c => (double)c.Price))), warnings.ToArray(), visual?.Version, discounts);
    }

    private static Comparable[] Similar(ModelSnapshot model, double[] x, MarketFeatures f)
    {
        var excluded = model.Outliers.ToHashSet();
        // Distance in standardized hardware features only. Condition is displayed separately.
        double Distance(TrainingPoint p) => Math.Sqrt(Enumerable.Range(0, 12)
            .Sum(i => Math.Pow((x[i] - p.X[i]) / model.Fit.Scales[i], 2)) / 12)
            + (f.Family != null && p.Features.Family != f.Family ? 0.25 : 0);
        var offers = model.Sample.Where(p => !p.Correction && !excluded.Contains(p.Key) &&
                p.X[11] == x[11] && Math.Abs(p.X[1] - x[1]) <= 3 && Math.Abs(p.X[0] - x[0]) <= 1 &&
                p.X[9] == x[9])
            .Select(p => new Comparable(p.Title, p.Source, p.Date, p.Price, p.Features, Distance(p)))
            .Where(c => c.Distance <= 1.5).OrderBy(c => c.Distance).Take(5).ToArray();
        if (offers.Length < 4) return offers;
        var prices = offers.Select(c => (double)c.Price);
        double lo = Hedonic.Quantile(prices, 0.25), hi = Hedonic.Quantile(prices, 0.75), margin = 1.5 * (hi - lo);
        return offers.Select(c => c with { OutsideIqr = (double)c.Price < lo - margin || (double)c.Price > hi + margin }).ToArray();
    }
}
