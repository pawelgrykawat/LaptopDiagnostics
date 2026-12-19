using System.Net.Sockets;
using LaptopDiagnostics.Application;
using Npgsql;

namespace LaptopDiagnostics.Infrastructure;

internal static class DatabaseFailureClassifier
{
    internal static DatabaseProbeResult Classify(Exception exception)
    {
        var causes = Enumerate(exception).ToArray();
        var postgres = causes.OfType<PostgresException>().FirstOrDefault();
        if (postgres is not null)
        {
            var category = postgres.SqlState switch
            {
                "28P01" or "28000" => DatabaseFailure.AuthenticationDenied,
                "3D000" => DatabaseFailure.DatabaseNotFound,
                "42501" => DatabaseFailure.PermissionDenied,
                _ => DatabaseFailure.Other
            };
            // SQLSTATE is a five-character code. Avoid returning arbitrary text.
            string? state = postgres.SqlState.Length == 5 &&
                postgres.SqlState.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c))
                ? postgres.SqlState : null;
            return DatabaseProbeResult.Failed(category, state, postgres.GetType().Name);
        }

        if (causes.Any(e => e is TimeoutException ||
            e is SocketException { SocketErrorCode: SocketError.TimedOut }))
            return DatabaseProbeResult.Failed(DatabaseFailure.Timeout);
        if (causes.Any(e => e is SocketException) ||
            (causes.Any(e => e is IOException) &&
             !causes.Any(e => e is System.Security.Authentication.AuthenticationException)))
            return DatabaseProbeResult.Failed(DatabaseFailure.NetworkUnavailable);

        return DatabaseProbeResult.Failed(DatabaseFailure.Other,
            exceptionType: causes.Last().GetType().Name);
    }

    private static IEnumerable<Exception> Enumerate(Exception exception)
    {
        yield return exception;
        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
                foreach (var cause in Enumerate(inner)) yield return cause;
        }
        else if (exception.InnerException is { } inner)
        {
            foreach (var cause in Enumerate(inner)) yield return cause;
        }
    }
}
