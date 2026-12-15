namespace LaptopDiagnostics.Agent.Core;

internal sealed record CimQuery(IReadOnlyList<CimRow> Rows, Exception? Error)
{
    public string? ErrorMessage => Error?.Message;
    public LaptopDiagnostics.Contracts.HardwareReading<T>? Problem<T>(string source) where T : notnull =>
        Error is null ? null : ReadingErrors.From<T>(source, Error);

    public static async Task<CimQuery> ReadAsync(
        ICimSource source, string className, IReadOnlyList<string> properties, CancellationToken token,
        string namespaceName = ICimSource.DefaultNamespace)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var rows = await source.QueryAsync(className, properties, token, namespaceName).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return new(rows, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return new([], exception);
        }
    }

    public CimRow First(string className, bool required = true) => Rows.Count > 0
        ? Rows[0]
        : new CimRow(new Dictionary<string, CimProperty>())
        {
            Error = Error,
            ErrorMessage = ErrorMessage ?? (required ? $"No instance of class {className}." : null),
            MissingInstance = required && ErrorMessage is null
        };
}
