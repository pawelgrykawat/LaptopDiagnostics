using System.Net.Sockets;
using System.Security.Authentication;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace LaptopDiagnostics.UnitTests;

public sealed class DatabaseFailureTests
{
    private const string Secret = "synthetic-password-505";

    [Theory]
    [InlineData("28P01", DatabaseFailure.AuthenticationDenied)]
    [InlineData("28000", DatabaseFailure.AuthenticationDenied)]
    [InlineData("3D000", DatabaseFailure.DatabaseNotFound)]
    [InlineData("42501", DatabaseFailure.PermissionDenied)]
    [InlineData("XX000", DatabaseFailure.Other)]
    public void MapsSqlStateWithoutExceptionText(string sqlState, DatabaseFailure expected)
    {
        var exception = new PostgresException($"Password={Secret}", "ERROR", "ERROR", sqlState);
        var result = DatabaseFailureClassifier.Classify(new NpgsqlException("Wrapper", exception));
        Assert.Equal(expected, result.Failure);
        Assert.Equal(sqlState, result.SqlState);
        Assert.Equal(nameof(PostgresException), result.ExceptionType);
        Assert.DoesNotContain(Secret, result.ToString());
    }

    [Fact]
    public void MapsNestedTimeoutAndNetworkErrors()
    {
        Assert.Equal(DatabaseFailure.Timeout, DatabaseFailureClassifier.Classify(
            new NpgsqlException(Secret, new TimeoutException(Secret))).Failure);
        Assert.Equal(DatabaseFailure.Timeout, DatabaseFailureClassifier.Classify(
            new SocketException((int)SocketError.TimedOut)).Failure);
        Assert.Equal(DatabaseFailure.NetworkUnavailable, DatabaseFailureClassifier.Classify(
            new AggregateException(new SocketException((int)SocketError.ConnectionRefused),
                new SocketException((int)SocketError.HostUnreachable))).Failure);
        Assert.Equal(DatabaseFailure.NetworkUnavailable, DatabaseFailureClassifier.Classify(
            new NpgsqlException(Secret, new IOException(Secret))).Failure);
    }

    [Fact]
    public void ReportsTypeForUnclassifiedTlsErrorWithoutMessage()
    {
        var result = DatabaseFailureClassifier.Classify(new NpgsqlException(Secret,
            new AuthenticationException(Secret)));
        Assert.Equal(DatabaseFailure.Other, result.Failure);
        Assert.Equal(nameof(AuthenticationException), result.ExceptionType);
        Assert.DoesNotContain(Secret, result.ToString());
    }

    [Theory]
    [InlineData(null, DatabaseFailure.MissingConfiguration)]
    [InlineData("Host=localhost;Database=laptopdiagnostics_dev;Password=synthetic-password-505",
        DatabaseFailure.DisallowedDatabase)]
    [InlineData("Host=localhost;Database=laptopdiagnostics_test;Password='synthetic-password-505",
        DatabaseFailure.InvalidConnectionString)]
    [InlineData("Database=laptopdiagnostics_test;Password=synthetic-password-505",
        DatabaseFailure.InvalidConnectionString)]
    public async Task InvalidConfigurationIsDiagnosedAndLoggedWithoutSecret(
        string? connection, DatabaseFailure expected)
    {
        var logger = new RecordingLoggerProvider();
        var services = new ServiceCollection()
            .AddLogging(builder => builder.AddProvider(logger))
            .AddInfrastructure(DatabaseTarget.IntegrationTest, connection);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IDatabaseProbe>()
            .ProbeAsync(CancellationToken.None);
        Assert.Equal(expected, result.Failure);
        Assert.False(result.IsAvailable);
        Assert.DoesNotContain(Secret, result.ToString());
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains(expected.ToString(), warning);
        Assert.Contains("SqlState=-", warning);
        Assert.DoesNotContain(Secret, warning);
    }

    [Fact]
    public void ValidConnectionStringRetainsQuotedPassword()
    {
        const string password = Secret + ";\"ł";
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = "localhost", Database = "laptopdiagnostics_test", Password = password
        };
        var (connection, failure) = DatabaseServices.Validate(DatabaseTarget.IntegrationTest, builder.ConnectionString);
        Assert.Null(failure);
        Assert.Equal(password, new NpgsqlConnectionStringBuilder(connection).Password);
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        internal List<string> Warnings { get; } = [];
        public ILogger CreateLogger(string categoryName) => new RecordingLogger(Warnings);
        public void Dispose() { }

        private sealed class RecordingLogger(List<string> warnings) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                Assert.Null(exception);
                warnings.Add(formatter(state, exception));
            }
        }
    }
}
