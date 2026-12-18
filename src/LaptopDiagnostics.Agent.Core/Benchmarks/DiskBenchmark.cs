using System.Buffers.Binary;
using System.Runtime.Versioning;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core.Benchmarks;

public sealed class DiskBenchmark
{
    internal static readonly BenchmarkMethod Write = new("DISK-SW", "1.1", "MB/s", 2);
    internal static readonly BenchmarkMethod Read = new("DISK-SR", "1.1", "MB/s", 2);
    private const int Passes = 3;
    private const int Seed = 0x51D320;
    private const int MarkerSize = 16;
    private enum PassKind { Write, Read, Verify }
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);
    private readonly TimeProvider clock;
    private readonly Func<PowerSnapshot> power;
    private readonly INvmeSource? nvme;
    private readonly string version;

    internal DiskBenchmark(string version, TimeProvider clock, Func<PowerSnapshot> power, INvmeSource? nvme)
    {
        this.version = version;
        this.clock = clock;
        this.power = power;
        this.nvme = nvme;
    }

    public static string TempVolume => DiskTarget.VolumeOf(Path.GetTempPath());

    [SupportedOSPlatform("windows")]
    public static Task<BenchmarkResult[]> RunAsync(string version, bool enabled, string confirmedVolume,
        IProgress<BenchmarkProgress>? progress, CancellationToken token) => Task.Run(async () =>
    {
        var runner = new DiskBenchmark(version, TimeProvider.System, WindowsConditions.Power, new WindowsNvmeSource());
        var start = runner.clock.GetTimestamp();
        progress?.Report(new(Write.Id, 0, Passes, 75));
        var target = new DiskTarget("", new(confirmedVolume, DiskTarget.Size, DiskTarget.Block));
        BenchmarkReason? skip = enabled ? null : BenchmarkReason.Disabled;
        if (enabled && !token.IsCancellationRequested)
        {
            try
            {
                target = await DiskTarget.ResolveAsync(Path.GetTempPath(), new WmiCimSource(), token);
                if (target.Context.Volume != confirmedVolume) skip = BenchmarkReason.UnsafeVolume;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OperationCanceledException)
            {
                skip = BenchmarkReason.UnsafeVolume;
            }
        }
        return await runner.MeasureAsync(target, new DiskFile(target.DirectoryPath), start, progress, token, skip);
    });

    private double? Temperature(DiskTarget target)
    {
        if (nvme == null || target.Context.BusType != 17 || target.Number == null) return null;
        try
        {
            var reading = NvmeParser.Parse(nvme.Read(target.Number.Value)).Value?.Celsius;
            return reading != null && reading.TryGetValue(out double c) ? c : null;
        }
        catch (Exception) { return null; }
    }

    internal async Task<BenchmarkResult[]> MeasureAsync(DiskTarget target, IDiskFile file, long start,
        IProgress<BenchmarkProgress>? progress, CancellationToken token, BenchmarkReason? skip = null)
    {
        DiskContext context = target.Context;
        BenchmarkContext Snapshot() => new(clock.GetUtcNow(), version, 1, context.BlockBytes, power(), [], []);
        var write = new BenchmarkRun(Write, Snapshot());
        var read = new BenchmarkRun(Read, write.Context);
        BenchmarkResult? sw = null, sr = null;
        DiskCleanup cleanup = DiskCleanup.NoFile;
        int? mismatchedBlocks = null;
        bool attempted = false;
        try
        {
            token.ThrowIfCancellationRequested();
            skip ??= target.Check();
            if (skip == null)
            {
                context = context with { TemperatureBefore = Temperature(target) };
                using var buffer = new AlignedBlock();
                var pattern = new byte[DiskTarget.Block];
                new Random(Seed).NextBytes(pattern);
                pattern.AsSpan().CopyTo(buffer.GetSpan());
                token.ThrowIfCancellationRequested();
                attempted = true;
                using var stream = file.Create();
                var (logical, physical) = file.Sectors(stream);
                context = context with { LogicalSector = logical, PhysicalSector = physical };
                if (!buffer.Aligned(logical) || !buffer.Aligned(physical))
                    skip = BenchmarkReason.InvalidSector;
                else
                {
                    await PassAsync(stream, buffer.Memory, pattern, context.FileBytes, PassKind.Write, token);
                    for (int i = 1; i <= Passes; i++)
                    {
                        progress?.Report(new(Write.Id, i, Passes, 75 + i * 3.5));
                        var pass = await PassAsync(stream, buffer.Memory, pattern, context.FileBytes, PassKind.Write, token);
                        write.Trials.Add(Throughput(context.FileBytes, pass.Elapsed));
                    }
                    sw = write.Finish();
                    read.Context = Snapshot();
                    for (int i = 1; i <= Passes; i++)
                    {
                        progress?.Report(new(Read.Id, i, Passes, 75 + (Passes + i) * 3.5));
                        var pass = await PassAsync(stream, buffer.Memory, pattern, context.FileBytes, PassKind.Read, token);
                        read.Trials.Add(Throughput(context.FileBytes, pass.Elapsed));
                    }
                    progress?.Report(new(Read.Id, Passes, Passes, 98) { IsVerification = true });
                    var verification = await PassAsync(stream, buffer.Memory, pattern, context.FileBytes, PassKind.Verify, token);
                    mismatchedBlocks = verification.Mismatches;
                    sr = mismatchedBlocks == 0 ? read.Finish() : read.Finish(BenchmarkStatus.Failed, BenchmarkReason.DataMismatch);
                }
            }
            if (skip != null)
            {
                sw = write.Finish(BenchmarkStatus.Skipped, skip);
                sr = read.Finish(BenchmarkStatus.Skipped, skip);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            sw ??= write.Finish(BenchmarkStatus.Cancelled);
            sr ??= read.Finish(BenchmarkStatus.Cancelled);
        }
        catch (Exception ex)
        {
            var reason = ex switch
            {
                TimeoutException or OperationCanceledException => BenchmarkReason.TimeLimit,
                UnauthorizedAccessException => BenchmarkReason.AccessDenied,
                OutOfMemoryException => BenchmarkReason.AllocationFailure,
                _ => BenchmarkReason.ExecutionError
            };
            sr ??= sw == null ? read.Finish(BenchmarkStatus.Skipped, BenchmarkReason.IncompleteWrite)
                : read.Finish(BenchmarkStatus.Failed, reason);
            sw ??= write.Finish(BenchmarkStatus.Failed, reason);
            if (sr.Status == BenchmarkStatus.Completed) cleanup = DiskCleanup.Failed;
        }
        finally
        {
            if (attempted)
            {
                try
                {
                    var outcome = file.Cleanup();
                    if (cleanup != DiskCleanup.Failed) cleanup = outcome;
                }
                catch (Exception) { cleanup = DiskCleanup.Failed; }
            }
        }
        context = context with
        {
            Cleanup = cleanup, TemperatureAfter = attempted ? Temperature(target) : null,
            PhaseDuration = clock.GetElapsedTime(start)
        };
        return [sw! with { Context = write.Context with { Disk = context } },
            sr! with { Context = read.Context with { Disk = context with { MismatchedBlocks = mismatchedBlocks } } }];
    }

    private static BenchmarkTrial Throughput(int bytes, TimeSpan elapsed) =>
        new(bytes / 1e6 / elapsed.TotalSeconds, elapsed);

    internal static void Stamp(Span<byte> block, int blockIndex)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(block, (ulong)blockIndex);
        BinaryPrimitives.WriteUInt64LittleEndian(block[8..], Seed);
    }

    private static bool Matches(ReadOnlySpan<byte> block, ReadOnlySpan<byte> pattern, int blockIndex) =>
        BinaryPrimitives.ReadUInt64LittleEndian(block) == (ulong)blockIndex &&
        BinaryPrimitives.ReadUInt64LittleEndian(block[8..]) == Seed &&
        block[MarkerSize..].SequenceEqual(pattern[MarkerSize..]);

    private async Task<(TimeSpan Elapsed, int Mismatches)> PassAsync(Stream stream, Memory<byte> block, byte[] pattern,
        int length, PassKind kind, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        stream.Position = 0;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Limit);
        int mismatches = 0;
        long start = clock.GetTimestamp();
        for (int offset = 0; offset < length; offset += block.Length)
        {
            deadline.Token.ThrowIfCancellationRequested();
            if (kind == PassKind.Write)
            {
                Stamp(block.Span, offset / block.Length);
                await stream.WriteAsync(block, deadline.Token).ConfigureAwait(false);
            }
            else
            {
                int count = await stream.ReadAsync(block, deadline.Token).ConfigureAwait(false);
                if (count != block.Length) throw new EndOfStreamException();
                if (kind == PassKind.Verify && !Matches(block.Span, pattern, offset / block.Length))
                    mismatches++;
            }
            deadline.Token.ThrowIfCancellationRequested();
            if (clock.GetElapsedTime(start) >= Limit) throw new TimeoutException();
        }
        var elapsed = clock.GetElapsedTime(start);
        return (elapsed, mismatches);
    }
}
