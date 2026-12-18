using LaptopDiagnostics.Contracts;
namespace LaptopDiagnostics.Agent.Core;

public sealed class SystemIdentityReader(ICimSource source)
{
    internal const string ClassName = "Win32_ComputerSystem";

    public async Task<SystemIdentity> ReadAsync(CancellationToken cancellationToken = default)
    {
        CimRow row = await ReadRowAsync(source, cancellationToken).ConfigureAwait(false);
        return ReadIdentity(row);
    }

    internal static async Task<CimRow> ReadRowAsync(ICimSource source, CancellationToken token)
    {
        var query = await CimQuery.ReadAsync(source, ClassName,
            ["Manufacturer", "Model", "SystemFamily", "TotalPhysicalMemory"], token).ConfigureAwait(false);
        return query.First(ClassName);
    }

    internal static SystemIdentity ReadIdentity(CimRow row) => new(
        row.Text(ClassName, "Manufacturer", SystemIdentityNormalizer.Normalize),
        row.Text(ClassName, "Model", SystemIdentityNormalizer.Normalize),
        row.Text(ClassName, "SystemFamily", SystemIdentityNormalizer.Normalize));
}
