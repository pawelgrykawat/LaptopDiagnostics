namespace LaptopDiagnostics.Agent.Core;

public sealed record ComputerSystemProperties(
    RawComputerSystemProperty Manufacturer,
    RawComputerSystemProperty Model,
    RawComputerSystemProperty SystemFamily)
{
    public static ComputerSystemProperties Capture(
        Func<string, string?> readProperty, CancellationToken cancellationToken)
    {
        return new(Read(nameof(Manufacturer)), Read(nameof(Model)), Read(nameof(SystemFamily)));

        RawComputerSystemProperty Read(string propertyName)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new(readProperty(propertyName));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return new(null, exception.Message);
            }
        }
    }
}

public readonly record struct RawComputerSystemProperty(string? Value, string? ErrorMessage = null);
