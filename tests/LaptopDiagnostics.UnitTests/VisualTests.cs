using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;

namespace LaptopDiagnostics.UnitTests;

public class VisualTests
{
    private static readonly ValuationRuleSet Rules = new(200, 150, 250, 0.25m, default, null);
    private static readonly TechnicalAssessment Original = new(Guid.NewGuid(), "1.1", TechnicalGrade.A, default,
        new([], [], [], [], "nie oceniono"));
    private static VisualAssessment Inspect(params Damage[] ratings) => new(Original.ReportId, 1, Guid.NewGuid(), default, null,
        Enum.GetValues<VisualPart>().Select((part, i) => new VisualAssessmentItem(part, ratings.ElementAtOrDefault(i), null)).ToArray(),
        false, false, false, false);

    [Theory]
    [InlineData(Damage.None, TechnicalGrade.A, 0)]
    [InlineData(Damage.Unassessed, TechnicalGrade.A, 0)]
    [InlineData(Damage.Minor, TechnicalGrade.A, 2)]
    [InlineData(Damage.Visible, TechnicalGrade.A, 6)]
    [InlineData(Damage.Severe, TechnicalGrade.C, 12)]
    public void ScaleSeparatesPriceAndGrade(Damage rating, TechnicalGrade grade, int percent)
    {
        var v = Inspect(rating);
        Assert.Equal(grade, v.Apply(Original).Grade);
        Assert.Equal(1 - percent / 100m, ValuationCalculator.VisualCorrections(v, Rules, []).Kv);
    }

    [Fact]
    public void CriticalDamageReplacesCosmeticDeduction()
    {
        var v = Inspect(Damage.Minor, Damage.Severe, Damage.Visible, Damage.None, Damage.Severe, Damage.None, Damage.Severe, Damage.Visible)
            with
        { Cracked = true, BrokenHinge = true, MissingCharger = true, Swollen = true };
        Assert.Equal(TechnicalGrade.D, (v with { Swollen = false, BrokenHinge = false }).Apply(Original).Grade);
        Assert.Equal(TechnicalGrade.D, (v with { Swollen = false, Cracked = false }).Apply(Original).Grade);
        Assert.Equal(TechnicalGrade.E, v.Apply(Original with { Grade = TechnicalGrade.E }).Grade);
        var assessment = v.Apply(Original);
        Assert.DoesNotContain(assessment.Details.Findings, f => f.Impact == Impact.C);
        var result = ValuationCalculator.VisualCorrections(v, Rules, []);
        Assert.Equal(.92m, result.Kv);
        Assert.Equal(780, result.Costs.Sum(c => c.Amount));
        Assert.Equal(2, result.Discounts.Length);
    }

    [Fact]
    public void BatteryCostsOnceAndSafetySurvivesIncompleteTests()
    {
        var v = Inspect() with { Swollen = true };
        var a = v.Apply(Original with
        {
            Grade = TechnicalGrade.Unverified,
            Details = Original.Details with
            {
                Findings = [new("BATTERY-HEALTH", Impact.C, "Bateria 1 · WMI", "Kondycja", "52", "<60", "%")]
            }
        });
        Assert.Equal(TechnicalGrade.D, a.Grade);
        Assert.Contains(a.Details.Findings, f => f.Description == VisualAssessment.Safety);
        var costs = ValuationCalculator.Repairs(a, Rules, []);
        Assert.Equal("Standardowa", costs.Variant);
        Assert.Equal(200, Assert.Single(ValuationCalculator.VisualCorrections(v, Rules, costs.Costs).Costs).Amount);
    }

    [Fact]
    public void CapAndMissingInspection()
    {
        var v = Inspect(Damage.Severe, Damage.Severe, Damage.Severe);
        Assert.Equal(.70m, ValuationCalculator.VisualCorrections(v, Rules, []).Kv);
        Assert.Equal(.90m, ValuationCalculator.VisualCorrections(v, Rules with { Visual = new(Limit: 10) }, []).Kv);
        Assert.Equal(1, ValuationCalculator.VisualCorrections(null, Rules, []).Kv);
        Assert.False(Inspect().Assessed);
    }
}
