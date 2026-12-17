using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core.Benchmarks;

internal sealed record DiskTarget(string DirectoryPath, DiskContext Context, uint? Number = null)
{
    internal const int Block = 1 << 20;
    internal const int Size = 1 << 30;
    internal const long RequiredSpace = Size + (5L << 30);

    internal static string VolumeOf(string path) =>
        path is [var drive, ':', '\\' or '/', ..] && char.IsAsciiLetter(drive)
            ? $"{char.ToUpperInvariant(drive)}:" : "";

    internal BenchmarkReason? Check()
    {
        if (Context.Volume.Length == 0) return BenchmarkReason.UnsafeVolume;
        if (Number == null || Context.BusType == null) return BenchmarkReason.UnknownDisk;
        if (Context.BusType is not (17 or 11 or 3 or 10 or 8)) return BenchmarkReason.UnsupportedBus;
        if (Context.FreeBytes is null or < RequiredSpace) return BenchmarkReason.InsufficientSpace;
        return null;
    }

    internal static async Task<DiskTarget> ResolveAsync(string temp, ICimSource source, CancellationToken token)
    {
        string volume = VolumeOf(temp);
        var target = new DiskTarget(Path.Combine(temp, "LaptopDiagnostics"), new(volume, Size, Block));
        if (volume.Length == 0) return target;
        var drive = new DriveInfo(volume);
        if (drive.DriveType != DriveType.Fixed || !LocalPath(temp))
            return target with { Context = target.Context with { Volume = "" } };

        var reader = new PeripheralReader(source);
        int? number = await reader.FindDiskNumberAsync(volume[0], token).ConfigureAwait(false);
        if (!number.HasValue) return target;

        // Only the TEMP partition determines the target. An internal agent disk is eligible.
        var inventory = await reader.ReadDisksAsync(AppContext.BaseDirectory, token).ConfigureAwait(false);
        var matches = inventory.Disks.Items.Where(d => uint.TryParse(d.DeviceId.Value, out uint id) && id == number).ToArray();
        if (matches.Length != 1) return target;
        var disk = matches[0];
        return target with
        {
            Number = (uint)number.Value,
            Context = target.Context with
            {
                FreeBytes = drive.AvailableFreeSpace,
                Model = disk.Model.Value ?? disk.FriendlyName.Value,
                BusType = disk.BusType.TryGetValue(out int bus) ? bus : null,
                MediaType = disk.MediaType.TryGetValue(out int media) ? media : null
            }
        };
    }

    internal static bool LocalPath(string path)
    {
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }
}
