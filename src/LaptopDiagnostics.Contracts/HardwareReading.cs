namespace LaptopDiagnostics.Contracts;

public enum ReadingFailureReason
{
    TechnicalError,
    MissingInstance
}

public sealed class HardwareReading<T> where T : notnull
{
    [System.Text.Json.Serialization.JsonConstructor]
    internal HardwareReading(ReadingStatus status, string source, T? value, string? rawValue, string? errorMessage,
        ReadingFailureReason? failureReason = null, NotAvailableReason? unavailableReason = null,
        QualityReason qualityReason = QualityReason.None)
    {
        Status = status;
        Source = source;
        Value = value;
        RawValue = rawValue;
        ErrorMessage = errorMessage;
        FailureReason = failureReason;
        UnavailableReason = unavailableReason;
        QualityReason = qualityReason;
    }

    /// <summary>Contains a usable value only when <see cref="Status"/> is <see cref="ReadingStatus.Ok"/>.</summary>
    public T? Value { get; }
    public ReadingStatus Status { get; }
    public string Source { get; }
    public string? RawValue { get; }
    public string? ErrorMessage { get; }
    public ReadingFailureReason? FailureReason { get; }

    public NotAvailableReason? UnavailableReason { get; }
    public QualityReason QualityReason { get; }
    public ReadingQuality Quality => QualityReason == QualityReason.None ? ReadingQuality.Normal : ReadingQuality.Suspect;

    public static HardwareReading<T> AccessDenied(string source) =>
        new(ReadingStatus.AccessDenied, source, default, null, null);

    public bool TryGetValue([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T value)
    {
        value = Value!;
        return Status == ReadingStatus.Ok;
    }

    public static HardwareReading<T> Ok(string source, T value, string? rawValue = null, QualityReason quality = QualityReason.None)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(ReadingStatus.Ok, source, value, rawValue, null, qualityReason: quality);
    }

    public static HardwareReading<T> NotAvailable(string source, string? rawValue = null,
        NotAvailableReason reason = NotAvailableReason.MissingValue) =>
        new(ReadingStatus.NotAvailable, source, default, rawValue, null, unavailableReason: reason);

    public static HardwareReading<T> Failed(string source, string errorMessage,
        ReadingFailureReason reason = ReadingFailureReason.TechnicalError) =>
        new(ReadingStatus.Failed, source, default, null, errorMessage, reason);
}
