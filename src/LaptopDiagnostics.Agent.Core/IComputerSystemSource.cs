namespace LaptopDiagnostics.Agent.Core;

public interface IComputerSystemSource
{
    string Name { get; }

    Task<ComputerSystemProperties> ReadAsync(CancellationToken cancellationToken);
}
