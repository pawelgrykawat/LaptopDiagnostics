namespace LaptopDiagnostics.Contracts;

public sealed class HardwareReading<T> where T : class
{
    private HardwareReading(ReadingStatus status, string source, T? value, string? rawValue, string? errorMessage)
    {
        Status = status;
        Source = source;
        Value = value;
        RawValue = rawValue;
        ErrorMessage = errorMessage;
    }

    public T? Value { get; }
    public ReadingStatus Status { get; }
    public string Source { get; }
    public string? RawValue { get; }
    public string? ErrorMessage { get; }

    public static HardwareReading<T> Ok(string source, T value, string? rawValue)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(ReadingStatus.Ok, source, value, rawValue, null);
    }

    public static HardwareReading<T> NotAvailable(string source, string? rawValue) =>
        new(ReadingStatus.NotAvailable, source, null, rawValue, null);

    public static HardwareReading<T> Failed(string source, string errorMessage) =>
        new(ReadingStatus.Failed, source, null, null, errorMessage);
}
