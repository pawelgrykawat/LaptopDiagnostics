using System.Management;
using System.Runtime.Versioning;

namespace LaptopDiagnostics.Agent.Core;

[SupportedOSPlatform("windows")]
public sealed class WmiComputerSystemSource : IComputerSystemSource
{
    public string Name => "WMI Win32_ComputerSystem";

    public Task<ComputerSystemProperties> ReadAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Query(cancellationToken), cancellationToken);

    private static ComputerSystemProperties Query(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        const string query = "SELECT Manufacturer, Model, SystemFamily FROM Win32_ComputerSystem";
        var options = new System.Management.EnumerationOptions
        {
            ReturnImmediately = true,
            Rewindable = false,
            Timeout = TimeSpan.FromSeconds(5)
        };
        using var searcher = new ManagementObjectSearcher(
            new ManagementScope(@"root\CIMV2"), new ObjectQuery(query), options);
        using var results = searcher.Get();
        cancellationToken.ThrowIfCancellationRequested();

        using var enumerator = results.GetEnumerator();
        if (!enumerator.MoveNext())
        {
            return new(default, default, default);
        }

        using var system = enumerator.Current;
        return ComputerSystemProperties.Capture(
            propertyName => ReadProperty(system, propertyName), cancellationToken);
    }

    private static string? ReadProperty(ManagementBaseObject system, string propertyName)
    {
        try
        {
            return (string?)system[propertyName];
        }
        catch (ManagementException exception) when (exception.ErrorCode == ManagementStatus.NotFound)
        {
            return null;
        }
    }
}
