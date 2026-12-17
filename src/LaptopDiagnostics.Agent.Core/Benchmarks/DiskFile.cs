using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core.Benchmarks;

internal sealed unsafe class AlignedBlock : MemoryManager<byte>
{
    private byte* pointer = (byte*)NativeMemory.AlignedAlloc(DiskTarget.Block, 4096);

    internal bool Aligned(int sector) => sector > 0 && DiskTarget.Block % sector == 0 &&
        (nuint)pointer % (uint)sector == 0;

    public override Span<byte> GetSpan()
    {
        ObjectDisposedException.ThrowIf(pointer == null, this);
        return new(pointer, DiskTarget.Block);
    }

    public override MemoryHandle Pin(int elementIndex = 0)
    {
        ObjectDisposedException.ThrowIf(pointer == null, this);
        if ((uint)elementIndex >= DiskTarget.Block) throw new ArgumentOutOfRangeException(nameof(elementIndex));
        return new MemoryHandle(pointer + elementIndex);
    }

    public override void Unpin() { }

    protected override void Dispose(bool disposing)
    {
        NativeMemory.AlignedFree(pointer);
        pointer = null;
    }
}

internal interface IDiskFile
{
    Stream Create();
    (int Logical, int Physical) Sectors(Stream stream);
    DiskCleanup Cleanup();
}

internal sealed class DiskFile(string directory) : IDiskFile
{
    private readonly string path = Path.Combine(directory, $"bench-{Guid.NewGuid():N}.tmp");
    private bool created;
    private bool directoryReady;

    public Stream Create()
    {
        if (Directory.Exists(directory) && !DiskTarget.LocalPath(directory))
            throw new UnauthorizedAccessException();
        Directory.CreateDirectory(directory);
        if (!DiskTarget.LocalPath(directory)) throw new UnauthorizedAccessException();
        directoryReady = true;

        // FileStream forwards the Win32 flag and owns the overlapped handle.
        // Buffer size 1 disables managed buffering. Every I/O uses our aligned memory.
        const FileOptions noBuffering = (FileOptions)0x20000000;
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1,
            noBuffering | FileOptions.WriteThrough | FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        created = true;
        return stream;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StorageInfo
    {
        public int Logical, Atomic, Performance, Effective, Flags, SectorOffset, PartitionOffset;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass,
        out StorageInfo info, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, [Out] char[] buffer, uint size, uint flags);

    public (int Logical, int Physical) Sectors(Stream stream)
    {
        var handle = ((FileStream)stream).SafeFileHandle;
        var chars = new char[32768];
        uint length = GetFinalPathNameByHandle(handle, chars, (uint)chars.Length, 0);
        if (length == 0 || length >= chars.Length ||
            !new string(chars, 0, (int)length).StartsWith(@"\\?\" + Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException();
        const int fileStorageInfo = 16;
        if (!GetFileInformationByHandleEx(handle, fileStorageInfo, out var info, Marshal.SizeOf<StorageInfo>()))
            return (0, 0);
        return (info.Logical, Math.Max(info.Atomic, info.Performance));
    }

    public DiskCleanup Cleanup()
    {
        if (created && File.Exists(path)) return DiskCleanup.Failed;
        if (directoryReady && Directory.Exists(directory))
        {
            if (!DiskTarget.LocalPath(directory)) return DiskCleanup.Failed;
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory, recursive: false);
        }
        return created ? DiskCleanup.Removed : DiskCleanup.NoFile;
    }
}
