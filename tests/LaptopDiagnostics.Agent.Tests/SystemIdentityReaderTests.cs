using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Tests;

public sealed class SystemIdentityReaderTests
{
    [Fact]
    public async Task TrimsAvailableValuesAndKeepsOriginalText()
    {
        var reader = CreateReader(new Dictionary<string, string?>
        {
            ["Manufacturer"] = "Example Devices  ",
            ["Model"] = "\tNotebook 42 ",
            ["SystemFamily"] = " Test Series "
        });

        SystemIdentity result = await reader.ReadAsync();

        AssertOk(result.Manufacturer, "Example Devices", "Example Devices  ", "Manufacturer");
        AssertOk(result.Model, "Notebook 42", "\tNotebook 42 ", "Model");
        AssertOk(result.SystemFamily, "Test Series", " Test Series ", "SystemFamily");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public async Task BlankOrNullValueIsUnavailable(string? rawValue)
    {
        var reader = CreateReader(new Dictionary<string, string?>
        {
            ["Manufacturer"] = "Example Devices",
            ["Model"] = rawValue
        });

        SystemIdentity result = await reader.ReadAsync();

        AssertUnavailable(result.Model, rawValue, "Model");
        AssertOk(result.Manufacturer, "Example Devices", "Example Devices", "Manufacturer");
    }

    [Fact]
    public async Task MissingPropertyIsUnavailable()
    {
        var reader = CreateReader(new Dictionary<string, string?> { ["Model"] = "Notebook 42" });

        SystemIdentity result = await reader.ReadAsync();

        AssertUnavailable(result.Manufacturer, null, "Manufacturer");
        AssertOk(result.Model, "Notebook 42", "Notebook 42", "Model");
        AssertUnavailable(result.SystemFamily, null, "SystemFamily");
    }

    [Theory]
    [InlineData("To be filled by O.E.M.")]
    [InlineData("To Be Filled By O.E.M.")]
    [InlineData("System manufacturer")]
    [InlineData("System Product Name")]
    [InlineData("System Version")]
    [InlineData("Default string")]
    [InlineData("Not Applicable")]
    [InlineData("N/A")]
    [InlineData("None")]
    [InlineData("OEM")]
    [InlineData("O.E.M.")]
    [InlineData("Not Specified")]
    [InlineData("Undefined")]
    [InlineData("0")]
    [InlineData("Unknown")]
    [InlineData("  unKNOWN\t")]
    public async Task PlaceholderIsUnavailableAndOriginalTextIsKept(string rawValue)
    {
        var reader = CreateReader(new Dictionary<string, string?> { ["Model"] = rawValue });

        SystemIdentity result = await reader.ReadAsync();

        AssertUnavailable(result.Model, rawValue, "Model");
    }

    [Fact]
    public async Task OnePropertyExceptionLeavesOtherReadingsAvailable()
    {
        var source = new FakeSource(token => Task.FromResult<IReadOnlyList<CimRow>>([CimRow.Capture(["Manufacturer", "Model", "SystemFamily"],
            property => property switch
            {
                "Manufacturer" => "Example Devices",
                "Model" => throw new InvalidOperationException("Synthetic property error"),
                "SystemFamily" => "Test Series",
                _ => null
            }, token)]));

        SystemIdentity result = await new SystemIdentityReader(source).ReadAsync();

        AssertOk(result.Manufacturer, "Example Devices", "Example Devices", "Manufacturer");
        AssertFailed(result.Model, "Synthetic property error", "Model");
        AssertOk(result.SystemFamily, "Test Series", "Test Series", "SystemFamily");
    }

    [Fact]
    public async Task SourceExceptionFailsAllReadings()
    {
        const string message = "Synthetic query error";
        var source = new FakeSource(_ =>
            Task.FromException<IReadOnlyList<CimRow>>(new InvalidOperationException(message)));

        SystemIdentity result = await new SystemIdentityReader(source).ReadAsync();

        AssertFailed(result.Manufacturer, message, "Manufacturer");
        AssertFailed(result.Model, message, "Model");
        AssertFailed(result.SystemFamily, message, "SystemFamily");
    }

    [Fact]
    public async Task CancellationBeforeReadDoesNotCallSource()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var source = new FakeSource(_ => throw new InvalidOperationException("Unexpected source call"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new SystemIdentityReader(source).ReadAsync(cancellation.Token));

        Assert.Equal(0, source.CallCount);
    }

    [Fact]
    public async Task CancellationDuringReadPropagatesFromSource()
    {
        using var cancellation = new CancellationTokenSource();
        var completion = new TaskCompletionSource<IReadOnlyList<CimRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new FakeSource(token => completion.Task.WaitAsync(token));

        Task<SystemIdentity> reading = new SystemIdentityReader(source).ReadAsync(cancellation.Token);
        Assert.Equal(1, source.CallCount);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
    }

    [Fact]
    public async Task CancellationDuringReadIsObservedEvenIfTheSourceReturnsData()
    {
        using var cancellation = new CancellationTokenSource();
        var completion = new TaskCompletionSource<IReadOnlyList<CimRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new FakeSource(_ => completion.Task);

        Task<SystemIdentity> reading = new SystemIdentityReader(source).ReadAsync(cancellation.Token);
        cancellation.Cancel();
        completion.SetResult([new CimRow(new Dictionary<string, CimProperty> { ["Manufacturer"] = new("Example Devices") })]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
    }

    [Fact]
    public async Task LenovoTypeCodeAndFamilyNameAreIndependent()
    {
        var reader = CreateReader(new Dictionary<string, string?>
        {
            ["Manufacturer"] = "LENOVO",
            ["Model"] = "20L5XXXX",
            ["SystemFamily"] = "ThinkPad T480"
        });

        SystemIdentity result = await reader.ReadAsync();

        AssertOk(result.Model, "20L5XXXX", "20L5XXXX", "Model");
        AssertOk(result.SystemFamily, "ThinkPad T480", "ThinkPad T480", "SystemFamily");
    }

    private static SystemIdentityReader CreateReader(IReadOnlyDictionary<string, string?> values) =>
        new(new FakeSource(token => Task.FromResult<IReadOnlyList<CimRow>>(
            [CimRow.Capture(["Manufacturer", "Model", "SystemFamily"], property => values.GetValueOrDefault(property), token)])));

    private static void AssertOk(HardwareReading<string> reading, string expected, string raw, string property)
    {
        Assert.Equal(ReadingStatus.Ok, reading.Status);
        Assert.Equal(expected, reading.Value);
        Assert.Equal(raw, reading.RawValue);
        Assert.Equal($"WMI Win32_ComputerSystem.{property}", reading.Source);
        Assert.Null(reading.ErrorMessage);
    }

    private static void AssertUnavailable(HardwareReading<string> reading, string? raw, string property)
    {
        Assert.Equal(ReadingStatus.NotAvailable, reading.Status);
        Assert.Null(reading.Value);
        Assert.Equal(raw, reading.RawValue);
        Assert.Equal($"WMI Win32_ComputerSystem.{property}", reading.Source);
        Assert.Null(reading.ErrorMessage);
    }

    private static void AssertFailed(HardwareReading<string> reading, string error, string property)
    {
        Assert.Equal(ReadingStatus.Failed, reading.Status);
        Assert.Null(reading.Value);
        Assert.Null(reading.RawValue);
        Assert.Equal($"WMI Win32_ComputerSystem.{property}", reading.Source);
        Assert.Equal(error, reading.ErrorMessage);
    }

    private sealed class FakeSource(Func<CancellationToken, Task<IReadOnlyList<CimRow>>> read) : ICimSource
    {
        public string Name => "Fake computer system";
        public int CallCount { get; private set; }

        public Task<IReadOnlyList<CimRow>> QueryAsync(string className, IReadOnlyList<string> properties, CancellationToken cancellationToken, string namespaceName = ICimSource.DefaultNamespace)
        {
            CallCount++;
            return read(cancellationToken);
        }
    }
}
