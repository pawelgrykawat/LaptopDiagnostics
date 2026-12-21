namespace LaptopDiagnostics.Domain;

public enum MarketChannel { Paste, Csv, Synthetic }

public sealed class MarketImportBatch
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid? UserId { get; init; }
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public required string Source { get; init; }
    public MarketChannel Channel { get; init; }
    public required string ParserVersion { get; init; }
    public int Recognized { get; init; }
    public int Skipped { get; set; }
    public int Rejected { get; init; }
    public DateTimeOffset? WithdrawnUtc { get; set; }
    public List<MarketObservation> Observations { get; } = [];
}

public sealed record MarketFeatures(string? Brand, string? Family, string? CpuBrand, string? CpuLine,
    int? Generation, string? Suffix, int? EstimatedYear, int? RamGB, int? DiskGB, string? Storage,
    string? Gpu, bool? Dedicated, decimal? Screen, string? Condition, int Confidence,
    string[] Missing, string[] Exclusions, string[] Warnings);

public sealed class MarketObservation
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid BatchId { get; init; }
    public DateOnly Observed { get; init; }
    public required string Source { get; init; }
    public required string Title { get; init; }
    public decimal Price { get; init; }
    public string Currency { get; init; } = "PLN";
    public string Market { get; init; } = "PL";
    public string PriceKind { get; init; } = "RetailAsking";
    public required MarketFeatures Features { get; init; }
    public bool IsSynthetic { get; init; }
    public required string Fingerprint { get; init; }
    public required string OfferKey { get; init; }
    public bool Excluded { get; init; }
}
