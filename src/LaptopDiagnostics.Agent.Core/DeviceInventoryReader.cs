using System.Text.RegularExpressions;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public sealed partial class DeviceInventoryReader(ICimSource source, string? agentBaseDirectory = null)
{
    // Firmware placeholder heuristics to validate on physical laptops.
    private static readonly HashSet<string> SerialPlaceholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "System Serial Number", "Chassis Serial Number", "0123456789", "123456789"
    };
    private static readonly HashSet<Guid> UuidPlaceholders =
    [
        Guid.Empty,
        Guid.Parse("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF"),
        Guid.Parse("03000200-0400-0500-0006-000700080009")
    ];

    public async Task<DeviceInventory> ReadAsync(CancellationToken token = default)
    {
        CimRow system = await SystemIdentityReader.ReadRowAsync(source, token).ConfigureAwait(false);
        DeviceIdentifiers identifiers = await ReadIdentifiersAsync(token).ConfigureAwait(false);
        WindowsDetails windows = await ReadWindowsAsync(token).ConfigureAwait(false);
        InventorySection<ProcessorDetails> processors = await ReadProcessorsAsync(token).ConfigureAwait(false);
        MemoryDetails memory = await ReadMemoryAsync(system, token).ConfigureAwait(false);
        var hardware = new PeripheralReader(source);
        var graphics = await hardware.ReadGraphicsAsync(token).ConfigureAwait(false);
        var disks = await hardware.ReadDisksAsync(agentBaseDirectory ?? AppContext.BaseDirectory, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new(SystemIdentityReader.ReadIdentity(system), identifiers, windows, processors, memory, graphics, disks);
    }

    private async Task<DeviceIdentifiers> ReadIdentifiersAsync(CancellationToken token)
    {
        const string bios = "Win32_BIOS";
        const string product = "Win32_ComputerSystemProduct";
        var serial = await QueryAsync(bios, ["SerialNumber"], token).ConfigureAwait(false);
        var uuid = await QueryAsync(product, ["UUID"], token).ConfigureAwait(false);
        return new(
            serial.First(bios).Text(bios, "SerialNumber", NormalizeSerial),
            uuid.First(product, required: false).Text(product, "UUID", NormalizeUuid));
    }

    private async Task<WindowsDetails> ReadWindowsAsync(CancellationToken token)
    {
        const string name = "Win32_OperatingSystem";
        var query = await QueryAsync(name, ["Caption", "Version", "BuildNumber", "OSArchitecture"], token).ConfigureAwait(false);
        CimRow row = query.First(name);
        return new(row.Text(name, "Caption"), row.Text(name, "Version"),
            row.Text(name, "BuildNumber"), row.Text(name, "OSArchitecture"));
    }

    private async Task<InventorySection<ProcessorDetails>> ReadProcessorsAsync(CancellationToken token)
    {
        const string name = "Win32_Processor";
        var query = await QueryAsync(name,
            ["Name", "Manufacturer", "NumberOfCores", "NumberOfLogicalProcessors", "MaxClockSpeed"], token).ConfigureAwait(false);
        return new(query.Rows.Select(row => new ProcessorDetails(
            row.Text(name, "Name", value => Whitespace().Replace(value.Trim(), " ")),
            row.Text(name, "Manufacturer"),
            row.Number(name, "NumberOfCores"),
            row.Number(name, "NumberOfLogicalProcessors"),
            row.Number(name, "MaxClockSpeed"))).ToArray(), query.ErrorMessage, query.Problem<bool>(name));
    }

    private async Task<MemoryDetails> ReadMemoryAsync(CimRow system, CancellationToken token)
    {
        const string name = "Win32_PhysicalMemory";
        var query = await QueryAsync(name, ["Capacity", "DeviceLocator", "BankLabel",
            "ConfiguredClockSpeed", "Speed", "Manufacturer", "PartNumber", "SMBIOSMemoryType"], token).ConfigureAwait(false);

        MemoryModule[] modules = query.Rows.Select(row => new MemoryModule(
            row.Capacity(name, "Capacity"), row.Text(name, "DeviceLocator"), row.Text(name, "BankLabel"),
            row.Number(name, "ConfiguredClockSpeed"), row.Number(name, "Speed"),
            row.Text(name, "Manufacturer"), row.Text(name, "PartNumber"),
            row.Number(name, "SMBIOSMemoryType"))).ToArray();

        const string totalSource = "WMI Win32_PhysicalMemory.Capacity (suma)";
        MemoryCapacity[] known = modules.Select(module => module.Capacity.Value).OfType<MemoryCapacity>().ToArray();
        // Use a wider accumulator so a bad firmware capacity cannot overflow the inventory.
        UInt128 bytes = 0;
        foreach (var capacity in known)
            bytes += capacity.Bytes;

        MemoryCapacity? sum = known.Length > 0 && bytes <= ulong.MaxValue ? new((ulong)bytes) : null;
        bool complete = sum is not null && known.Length == modules.Length;
        var total = complete ? HardwareReading<MemoryCapacity>.Ok(totalSource, sum!, null)
            : HardwareReading<MemoryCapacity>.NotAvailable(totalSource, null);

        return new(new(modules, query.ErrorMessage, query.Problem<bool>(name)), total, complete ? null : sum,
            system.Capacity(SystemIdentityReader.ClassName, "TotalPhysicalMemory"));
    }

    private Task<CimQuery> QueryAsync(string className, IReadOnlyList<string> properties, CancellationToken token) =>
        CimQuery.ReadAsync(source, className, properties, token);

    private static string? NormalizeSerial(string raw)
    {
        string? value = SystemIdentityNormalizer.Normalize(raw);
        return value is not null && !SerialPlaceholders.Contains(value) ? value : null;
    }

    private static string? NormalizeUuid(string raw) =>
        Guid.TryParse(SystemIdentityNormalizer.Normalize(raw), out Guid uuid) && !UuidPlaceholders.Contains(uuid)
            ? uuid.ToString("D").ToUpperInvariant()
            : null;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

}
