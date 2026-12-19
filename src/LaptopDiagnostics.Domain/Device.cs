namespace LaptopDiagnostics.Domain;

public enum IdentificationStatus { Confirmed, PendingReview }
public enum IdentifierKind { SmbiosUuid, SerialNumber }
public enum MatchKind { New, Existing, PendingReview }

public sealed class Device
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public IdentificationStatus Status { get; init; }
    public List<DeviceIdentifier> Identifiers { get; } = [];
}

public sealed class DeviceIdentifier
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid DeviceId { get; init; }
    public required IdentifierKind Kind { get; init; }
    public required string Manufacturer { get; init; }
    public required string Value { get; init; }
    public DateTimeOffset FirstSeenUtc { get; private set; }
    public DateTimeOffset LastSeenUtc { get; private set; }

    public void Observe(DateTimeOffset time)
    {
        if (FirstSeenUtc == default || time < FirstSeenUtc) FirstSeenUtc = time;
        if (time > LastSeenUtc) LastSeenUtc = time;
    }
}
