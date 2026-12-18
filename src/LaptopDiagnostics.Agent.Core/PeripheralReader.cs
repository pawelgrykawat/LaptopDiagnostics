using LaptopDiagnostics.Contracts;
using System.Globalization;

namespace LaptopDiagnostics.Agent.Core;

internal sealed class PeripheralReader(ICimSource source)
{
    private const string Storage = @"root\Microsoft\Windows\Storage";

    public async Task<InventorySection<GraphicsAdapter>> ReadGraphicsAsync(CancellationToken token)
    {
        const string name = "Win32_VideoController";
        var query = await CimQuery.ReadAsync(source, name,
            ["Name", "AdapterCompatibility", "DriverVersion", "PNPDeviceID", "VideoProcessor"], token).ConfigureAwait(false);
        var adapters = query.Rows.Select(row =>
        {
            var title = row.Text(name, "Name");
            var pnp = row.Text(name, "PNPDeviceID");
            return new GraphicsAdapter(title, row.Text(name, "AdapterCompatibility"),
                row.Text(name, "DriverVersion"), pnp, row.Text(name, "VideoProcessor"),
                ClassifyGraphics(title.Value, pnp.Value));
        }).ToArray();
        return new(adapters, query.ErrorMessage, query.Problem<bool>(name));
    }

    public async Task<DiskInventory> ReadDisksAsync(string agentDirectory, CancellationToken token)
    {
        const string name = "MSFT_PhysicalDisk";
        bool isUnc = agentDirectory.StartsWith(@"\\", StringComparison.Ordinal) ||
            agentDirectory.StartsWith("//", StringComparison.Ordinal);
        var origin = isUnc ? AgentDiskStatus.NotApplicable : AgentDiskStatus.Undetermined;
        var query = await CimQuery.ReadAsync(source, name,
            ["DeviceId", "FriendlyName", "Model", "MediaType", "BusType", "Size", "HealthStatus"], token, Storage)
            .ConfigureAwait(false);
        var ids = query.Rows.Select(row => row.Text(name, "DeviceId")).ToArray();
        int agentIndex = -1;
        if (!isUnc && ids.Length > 0 && agentDirectory is [var drive, ':', '\\' or '/', ..] && char.IsAsciiLetter(drive))
        {
            int? number = await FindDiskNumberAsync(drive, token).ConfigureAwait(false);
            int[] matches = Enumerable.Range(0, ids.Length).Where(index =>
                number.HasValue && uint.TryParse(ids[index].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) &&
                id == number.Value).ToArray();
            if (matches.Length == 1)
            {
                agentIndex = matches[0];
                origin = AgentDiskStatus.Identified;
            }
        }

        var disks = query.Rows.Select((row, index) =>
        {
            var bus = row.Number(name, "BusType", allowZero: true);
            return new PhysicalDisk(ids[index], row.Text(name, "FriendlyName"), row.Text(name, "Model"),
                row.Number(name, "MediaType", allowZero: true), bus, row.Capacity(name, "Size"),
                row.Number(name, "HealthStatus", allowZero: true),
                DiskRoleClassifier.Classify(bus.TryGetValue(out int code) ? code : null, index == agentIndex));
        }).ToArray();

        return new(new(disks, query.ErrorMessage, query.Problem<bool>(name)), origin);
    }

    internal async Task<int?> FindDiskNumberAsync(char drive, CancellationToken token)
    {
        const string name = "MSFT_Partition";
        var query = await CimQuery.ReadAsync(source, name, ["DriveLetter", "DiskNumber"], token, Storage)
            .ConfigureAwait(false);
        var matches = query.Rows
            .Where(row => char.ToUpperInvariant(row.DriveLetter("DriveLetter") ?? '\0') == char.ToUpperInvariant(drive))
            .Select(row => row.Number(name, "DiskNumber", allowZero: true))
            .ToArray();
        if (matches.Length == 0 || matches.Any(reading => !reading.TryGetValue(out _)))
            return null;

        return matches.All(reading => reading.Value == matches[0].Value) ? matches[0].Value : null;
    }

    private static GraphicsAdapterKind ClassifyGraphics(string? name, string? pnp)
    {
        // Heuristic to validate on hardware, especially non-PCI physical adapters.
        if (string.Equals(name, "Microsoft Basic Display Adapter", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "Microsoft Remote Display Adapter", StringComparison.OrdinalIgnoreCase) ||
            (pnp is not null && !pnp.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)))
            return GraphicsAdapterKind.VirtualOrSoftware;

        return pnp is not null ? GraphicsAdapterKind.Physical : GraphicsAdapterKind.Undetermined;
    }
}
