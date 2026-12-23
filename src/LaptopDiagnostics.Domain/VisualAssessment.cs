namespace LaptopDiagnostics.Domain;

public enum VisualPart { Case, Screen, Keyboard, Touchpad, Hinges, Ports, Battery, Completeness }
public enum Damage { Unassessed, None, Minor, Visible, Severe }
public sealed record VisualAssessmentItem(VisualPart Part, Damage Rating, string? Comment);
public sealed record VisualAssessment(Guid ReportId, int Version, Guid AuthorId, DateTimeOffset CreatedUtc,
    string? Notes, VisualAssessmentItem[] Items, bool Swollen, bool Cracked, bool BrokenHinge, bool MissingCharger)
{
    public bool Manual { get; init; } = true;
    public bool Assessed => Items.Any(i => i.Rating != Damage.Unassessed) || Swollen || Cracked || BrokenHinge || MissingCharger;
    public bool Critical(VisualPart part) => part switch
    {
        VisualPart.Screen => Cracked,
        VisualPart.Hinges => BrokenHinge,
        VisualPart.Battery => Swollen,
        VisualPart.Completeness => MissingCharger,
        _ => false
    };
    public static string Label(VisualPart part) => part switch
    {
        VisualPart.Case => "Obudowa",
        VisualPart.Screen => "Ekran",
        VisualPart.Keyboard => "Klawiatura",
        VisualPart.Touchpad => "Touchpad",
        VisualPart.Hinges => "Zawiasy",
        VisualPart.Ports => "Porty i złącza",
        VisualPart.Battery => "Bateria (wizualnie)",
        VisualPart.Completeness => "Kompletność",
        _ => throw new ArgumentOutOfRangeException(nameof(part))
    };
    public const string Safety = "Ryzyko pożaru — nie ładować, wymienić baterię";
    public TechnicalAssessment Apply(TechnicalAssessment assessment)
    {
        var details = assessment.Details;
        List<Finding> extra = [];
        void Add(string code, Impact impact, string message) =>
            extra.Add(new("VISUAL-" + code, impact, $"Oględziny nr {Version} · wprowadzone ręcznie", message, "", "", ""));
        if (Swollen) Add("BATTERY", Impact.D, Safety);
        if (Cracked) Add("SCREEN", Impact.D, "Pęknięta matryca");
        if (BrokenHinge) Add("HINGE", Impact.D, "Złamany lub uszkodzony zawias");
        if (MissingCharger) Add("CHARGER", Impact.Warning, "Brak zasilacza");
        foreach (var i in Items.Where(i => i.Rating == Damage.Severe && !Critical(i.Part)))
            Add(i.Part.ToString().ToUpperInvariant(), Impact.C, Label(i.Part) + " · poważne uszkodzenia");
        var grade = assessment.Grade;
        if (grade != TechnicalGrade.E && extra.Any(f => f.Impact == Impact.D)) grade = TechnicalGrade.D;
        if (grade is not (TechnicalGrade.E or TechnicalGrade.D) && extra.Any(f => f.Impact == Impact.C)) grade = TechnicalGrade.C;
        return assessment with
        {
            Grade = grade,
            RuleVersion = "1.1",
            Details = details with
            {
                VisualVersion = Version,
                VisualState = Assessed ? $"oględziny nr {Version} · wprowadzone ręcznie" : "nie oceniono",
                Findings = extra.Concat(details.Findings).OrderByDescending(f => f.Impact).ToArray()
            }
        };
    }
}

public sealed record VisualRates(decimal Minor = 2, decimal Visible = 6, decimal Severe = 12, decimal Limit = 30,
    decimal Screen = 350, decimal Hinge = 150, decimal Charger = 80);
public sealed record VisualDiscount(string Part, decimal Percent);
