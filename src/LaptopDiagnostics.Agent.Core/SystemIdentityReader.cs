using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public sealed class SystemIdentityReader(IComputerSystemSource source)
{
    public async Task<SystemIdentity> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ComputerSystemProperties properties;
        try
        {
            properties = await source.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var failure = new RawComputerSystemProperty(null, exception.Message);
            properties = new(failure, failure, failure);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new(
            ConvertReading(properties.Manufacturer, nameof(SystemIdentity.Manufacturer)),
            ConvertReading(properties.Model, nameof(SystemIdentity.Model)),
            ConvertReading(properties.SystemFamily, nameof(SystemIdentity.SystemFamily)));
    }

    private HardwareReading<string> ConvertReading(RawComputerSystemProperty property, string propertyName)
    {
        string readingSource = $"{source.Name}.{propertyName}";
        return property.ErrorMessage is { } message
            ? HardwareReading<string>.Failed(readingSource, message)
            : SystemIdentityNormalizer.Normalize(property.Value, readingSource);
    }
}
