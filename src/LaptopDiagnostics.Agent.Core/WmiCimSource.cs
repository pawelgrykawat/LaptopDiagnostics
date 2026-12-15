using System.Management;
using System.Runtime.Versioning;

namespace LaptopDiagnostics.Agent.Core;

[SupportedOSPlatform("windows")]
public sealed class WmiCimSource : ICimSource, IReliabilitySource
{
    // One instance per diagnostic run. Include queries used only for matching (e.g. partitions).
    public bool AccessDenied { get; private set; }

    private const string Storage = @"root\Microsoft\Windows\Storage";
    public Task<IReadOnlyList<CimRow>> ReadDirectAsync(uint disk, IReadOnlyList<string> fields, CancellationToken token) =>
        Task.Run(() => Query("MSFT_StorageReliabilityCounter", fields, Storage, token, disk), token);

    public Task<IReadOnlyList<CimRow>> ReadAssociatedAsync(uint disk, IReadOnlyList<string> fields, CancellationToken token) =>
        Task.Run(() => AssociatedCounters(disk, fields, token), token);

    private static IReadOnlyList<CimRow> AssociatedCounters(uint disk, IReadOnlyList<string> fields, CancellationToken token)
    {
        // ObjectId is the WMI key. Use the provider's path only locally, never display or log it.
        var scope = new ManagementScope(Storage);
        var lookup = new ObjectQuery($"SELECT DeviceId, ObjectId FROM MSFT_PhysicalDisk WHERE DeviceId = '{disk}'");
        using var searcher = new ManagementObjectSearcher(scope, lookup, Options());
        using var disks = searcher.Get();
        using var matches = disks.GetEnumerator();
        token.ThrowIfCancellationRequested();
        if (!matches.MoveNext()) return [];
        using var physical = (ManagementObject)matches.Current;
        if (matches.MoveNext())
        {
            matches.Current.Dispose();
            throw new InvalidDataException("Ambiguous physical disk.");
        }

        token.ThrowIfCancellationRequested();
        var query = new ObjectQuery($"ASSOCIATORS OF {{{physical.Path.RelativePath}}} WHERE " +
            "AssocClass=MSFT_PhysicalDiskToStorageReliabilityCounter ResultClass=MSFT_StorageReliabilityCounter");
        return ReadRows(scope, query, fields, token);
    }

    public Task<IReadOnlyList<CimRow>> QueryAsync(
        string className, IReadOnlyList<string> properties, CancellationToken cancellationToken,
        string namespaceName = ICimSource.DefaultNamespace) =>
        Task.Run(() => Query(className, properties, namespaceName, cancellationToken), cancellationToken);

    private IReadOnlyList<CimRow> Query(string className, IReadOnlyList<string> properties,
        string namespaceName, CancellationToken token, uint? disk = null)
    {
        static bool Denied(Exception? error) => error != null &&
            ReadingErrors.From<bool>("WMI", error).Status == Contracts.ReadingStatus.AccessDenied;
        try
        {
            var rows = Execute(className, properties, namespaceName, token, disk);
            if (rows.Any(row => row.Properties.Values.Any(p => Denied(p.Error)))) AccessDenied = true;
            return rows;
        }
        catch (Exception ex) when (Denied(ex))
        {
            AccessDenied = true;
            throw;
        }
    }

    private static IReadOnlyList<CimRow> Execute(string className, IReadOnlyList<string> properties,
        string namespaceName, CancellationToken token, uint? disk)
    {
        token.ThrowIfCancellationRequested();
        if (!namespaceName.Split('\\').All(IsIdentifier) ||
            !IsIdentifier(className) || properties.Count == 0 || properties.Any(name => !IsIdentifier(name)))
        {
            throw new ArgumentException("Invalid CIM namespace, class, or property name.");
        }

        string filter = disk.HasValue ? $" WHERE DeviceId = '{disk.Value}'" : "";
        var query = new ObjectQuery($"SELECT {string.Join(", ", properties)} FROM {className}{filter}");
        return ReadRows(new ManagementScope(namespaceName), query, properties, token);
    }

    private static System.Management.EnumerationOptions Options() => new()
    {
        ReturnImmediately = true, Rewindable = false, Timeout = TimeSpan.FromSeconds(5)
    };

    private static IReadOnlyList<CimRow> ReadRows(ManagementScope scope, ObjectQuery query,
        IReadOnlyList<string> properties, CancellationToken token)
    {
        using var searcher = new ManagementObjectSearcher(scope, query, Options());
        using var results = searcher.Get();
        using var enumerator = results.GetEnumerator();

        var rows = new List<CimRow>();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!enumerator.MoveNext())
            {
                token.ThrowIfCancellationRequested();
                return rows;
            }

            using var instance = enumerator.Current;
            rows.Add(CimRow.Capture(properties, name => ReadProperty(instance, name), token));
        }
    }

    private static bool IsIdentifier(string name) =>
        name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
        name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    private static object? ReadProperty(ManagementBaseObject instance, string name)
    {
        try
        {
            return instance[name];
        }
        catch (ManagementException exception) when (exception.ErrorCode == ManagementStatus.NotFound)
        {
            return null;
        }
    }
}
