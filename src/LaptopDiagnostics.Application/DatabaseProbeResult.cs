namespace LaptopDiagnostics.Application;

public enum DatabaseFailure
{
    None,
    MissingConfiguration,
    DisallowedDatabase,
    InvalidConnectionString,
    AuthenticationDenied,
    DatabaseNotFound,
    PermissionDenied,
    Timeout,
    NetworkUnavailable,
    Other
}

public sealed record DatabaseProbeResult(
    Version? ServerVersion,
    DatabaseFailure Failure,
    string? SqlState = null,
    string? ExceptionType = null)
{
    public bool IsAvailable => Failure == DatabaseFailure.None && ServerVersion is not null;

    public static DatabaseProbeResult Failed(DatabaseFailure failure, string? sqlState = null,
        string? exceptionType = null) => new(null, failure, sqlState, exceptionType);
}
