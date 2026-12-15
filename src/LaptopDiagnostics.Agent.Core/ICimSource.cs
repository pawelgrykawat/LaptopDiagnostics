namespace LaptopDiagnostics.Agent.Core;

public interface ICimSource
{
    const string DefaultNamespace = @"root\CIMV2";

    Task<IReadOnlyList<CimRow>> QueryAsync(string className, IReadOnlyList<string> properties,
        CancellationToken cancellationToken, string namespaceName = DefaultNamespace);
}
