namespace LaptopDiagnostics.Domain;

public sealed record TrainingPoint(string Key, DateOnly Date, string Source, string Title, decimal Price,
    MarketFeatures Features, double[] X, bool Correction = false);
public sealed record Validation(double Mae, double Mape, double MedianError, double? LogR2, double? PriceR2);
public sealed record Regression(double Intercept, double[] Means, double[] Scales, double[] Beta,
    double[] Min, double[] Max, double Sigma, double Lambda);
public sealed record ModelSnapshot(string[] Names, Regression Fit, Validation Metrics, TrainingPoint[] Sample,
    string[] Outliers, int WindowDays, int ReferenceYear, string ParserVersion);

public sealed record ValuationModel(bool Synthetic, DateTimeOffset TrainedUtc, Guid? AuthorId,
    DateOnly First, DateOnly Last, int Count, ModelSnapshot Snapshot)
{
    public long Id { get; init; }
    public string Version { get; init; } = "1.0";
}

public sealed record ValuationRuleSet(decimal Battery, decimal SmallDrive, decimal LargeDrive,
    decimal PartsFactor, DateTimeOffset CreatedUtc, Guid? AuthorId)
{
    public long Id { get; init; }
    public string Version { get; init; } = "1.1";
    public VisualRates? Visual { get; init; } = new();
}

public sealed record Contribution(string Feature, decimal Amount);
public sealed record Comparable(string Title, string Source, DateOnly Date, decimal Price, MarketFeatures Features,
    double Distance, bool OutsideIqr = false);
public sealed record Adjustment(string Reason, string Source, decimal Amount);
public sealed record Estimate(MarketFeatures Features, decimal BasePrice, decimal ModelPrice,
    decimal Price, decimal Lower, decimal Upper, string Confidence, string Variant, decimal Kv, decimal Kt,
    Contribution[] Contributions, Adjustment[] Adjustments, Comparable[] Comparables, decimal? ComparableMedian,
    string[] Warnings, int? VisualVersion = null, VisualDiscount[]? Discounts = null);

public sealed record Valuation(Guid ReportId, long AssessmentId, long ModelId, long RulesId,
    DateTimeOffset CreatedUtc, Guid? AuthorId, Estimate Result)
{
    public long Id { get; init; }
}

public sealed record ValuationDecision(long ValuationId, Guid AuthorId, DateTimeOffset CreatedUtc,
    decimal Price, string? Reason)
{
    public long Id { get; init; }
}
