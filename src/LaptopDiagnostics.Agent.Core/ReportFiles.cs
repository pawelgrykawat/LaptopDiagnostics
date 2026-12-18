using System.Text.Json;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public class ReportFiles
{
    protected virtual void Store(FileStream stream, ReadOnlySpan<byte> bytes)
    {
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    protected virtual void Move(string temp, string path) => File.Move(temp, path, overwrite: false);
    protected virtual byte[] Read(string path, int expectedSize)
    {
        using var file = File.OpenRead(path);
        if (file.Length != expectedSize) throw new InvalidDataException("Unexpected report size.");
        var bytes = new byte[expectedSize];
        file.ReadExactly(bytes);
        return bytes;
    }

    internal void Verify(string path, byte[] snapshot)
    {
        var actual = Read(path, snapshot.Length);
        var type = ReportJsonContext.Default.DiagnosticReport;
        var decoded = JsonSerializer.Deserialize(actual, type);
        if (decoded == null || !actual.AsSpan().SequenceEqual(snapshot) ||
            !JsonSerializer.SerializeToUtf8Bytes(decoded, type).AsSpan().SequenceEqual(snapshot))
            throw new InvalidDataException("Report verification failed.");
    }

    internal void Write(string path, byte[] snapshot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool moved = false;
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) Store(stream, snapshot);
            Move(temporary, path);
            moved = true;
            Verify(path, snapshot);
        }
        catch
        {
            // Never remove a pre-existing destination if Move failed.
            try { File.Delete(moved ? path : temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("Report save and cleanup failed.", ex);
            }
            throw;
        }
    }
}
