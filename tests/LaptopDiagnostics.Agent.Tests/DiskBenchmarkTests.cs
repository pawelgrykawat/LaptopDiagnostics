using LaptopDiagnostics.Agent.Core.Benchmarks;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Tests;

public sealed class DiskBenchmarkTests
{
    private static DiskTarget Target(int? bus = 17, long free = DiskTarget.RequiredSpace) =>
        new("synthetic", new("C:", DiskTarget.Block * 2, DiskTarget.Block, free, "Synthetic", bus, 4), 1);

    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(17)]
    public void AllowsInternalAgentDriveAtSpaceBoundary(int bus)
    {
        Assert.Null(Target(bus).Check());
        Assert.Equal(BenchmarkReason.InsufficientSpace, Target(bus, DiskTarget.RequiredSpace - 1).Check());
    }

    [Fact]
    public void RejectsUnknownAndUnlistedBusesIncludingUsbAndCards()
    {
        Assert.Equal(BenchmarkReason.UnknownDisk, Target(null).Check());
        Assert.Equal(BenchmarkReason.UnknownDisk, (Target() with { Number = null }).Check());
        foreach (int bus in Enumerable.Range(0, 256).Except([3, 8, 10, 11, 17]))
            Assert.Equal(BenchmarkReason.UnsupportedBus, Target(bus).Check());
    }

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\?\Volume{test}\folder")]
    [InlineData(@"C:folder")]
    [InlineData(@"\temp")]
    public void RequiresLocalDriveLetter(string path) => Assert.Empty(DiskTarget.VolumeOf(path));

    [Fact]
    public void AlignedBlockMatchesStandardSectors()
    {
        using var buffer = new AlignedBlock();
        Assert.True(buffer.Aligned(512));
        Assert.True(buffer.Aligned(4096));
        Assert.False(buffer.Aligned(520));
        Assert.False(buffer.Aligned(0));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(16)]
    public async Task VerifiesMarkerAndPayloadOnlyAfterTimedReads(int verificationCorruptionOffset)
    {
        var file = new FakeFile { VerificationCorruptionOffset = verificationCorruptionOffset };
        var results = await Run(file);
        Assert.Equal(8, file.Writes);
        Assert.Equal(8, file.Reads);
        Assert.Equal(3, results[0].ValidTrials);
        var read = results[1];
        // The fake corrupts every timed read. Their times survive independently of verification.
        Assert.Equal(3, read.ValidTrials);
        Assert.Equal(new[] { 2d, 4d, 6d }, read.Trials.Select(t => t.Elapsed.TotalSeconds));
        if (verificationCorruptionOffset >= 0)
        {
            Assert.Null(read.Median);
            Assert.Equal(BenchmarkReason.DataMismatch, read.Reason);
            Assert.Equal(2, read.Context.Disk!.MismatchedBlocks);
        }
        else
        {
            Assert.Equal(2.097152 / 4, read.Median!.Value, 8);
            Assert.Equal(0, read.Context.Disk!.MismatchedBlocks);
        }
        Assert.True(file.ClosedBeforeCleanup);
        Assert.Equal(DiskCleanup.Removed, read.Context.Disk!.Cleanup);
    }

    [Fact]
    public void DifferentBlockIndicesChangeTheMarkerOnly()
    {
        var first = Enumerable.Repeat((byte)0xab, 32).ToArray();
        var second = first.ToArray();
        DiskBenchmark.Stamp(first, 0);
        DiskBenchmark.Stamp(second, 1);
        Assert.False(first.AsSpan().SequenceEqual(second));
        Assert.Equal(first[8..], second[8..]);
        Assert.All(first[16..], value => Assert.Equal(0xab, value));
    }

    [Fact]
    public async Task VerificationHasTheSameTimeLimitAndCleansUp()
    {
        var file = new FakeFile { Fault = "verify-timeout" };
        var results = await Run(file);
        Assert.Equal(BenchmarkStatus.Completed, results[0].Status);
        Assert.Equal(BenchmarkReason.TimeLimit, results[1].Reason);
        Assert.Equal(3, results[1].ValidTrials);
        Assert.Null(results[1].Context.Disk!.MismatchedBlocks);
        Assert.Null(results[1].Median);
        Assert.True(file.ClosedBeforeCleanup);
    }

    [Theory]
    [InlineData("timeout", BenchmarkReason.TimeLimit)]
    [InlineData("write", BenchmarkReason.ExecutionError)]
    [InlineData("sector", BenchmarkReason.InvalidSector)]
    public async Task ReportsFailureAndCleansUp(string fault, BenchmarkReason reason)
    {
        var file = new FakeFile { Fault = fault };
        var results = await Run(file);
        Assert.Equal(reason, results[0].Reason);
        Assert.True(file.ClosedBeforeCleanup);
        Assert.Equal(0, file.Reads);
        if (fault == "sector") Assert.Equal(0, file.Writes);
    }

    [Fact]
    public async Task CancellationBetweenBlocksClosesStream()
    {
        using var cts = new CancellationTokenSource();
        var file = new FakeFile { Cancel = cts.Cancel };
        Assert.All(await Run(file, cts.Token), r => Assert.Equal(BenchmarkStatus.Cancelled, r.Status));
        Assert.Equal(3, file.Writes);
        Assert.True(file.ClosedBeforeCleanup);
    }

    [Fact]
    public async Task ExcludedTargetsNeverCreateFiles()
    {
        var file = new FakeFile();
        var runner = new DiskBenchmark("test", file.Clock, () => new(), null);
        foreach (var target in new[] { Target(7), Target(12), Target(13), Target(null), Target(17, 0) })
        {
            var results = await runner.MeasureAsync(target, file, 0, null, default);
            Assert.All(results, result => Assert.Equal(BenchmarkStatus.Skipped, result.Status));
        }
        var disabled = await runner.MeasureAsync(Target(), file, 0, null, default, BenchmarkReason.Disabled);
        Assert.All(disabled, result => Assert.Equal(BenchmarkReason.Disabled, result.Reason));
        Assert.False(file.CreateCalled);
    }

    [Fact]
    public async Task CreateNewCollisionDoesNotTouchExistingContent()
    {
        var file = new FakeFile { Fault = "collision" };
        var result = await Run(file);
        Assert.True(file.CreateCalled);
        Assert.Equal(0, file.Writes);
        Assert.Equal(BenchmarkStatus.Failed, result[0].Status);
        Assert.Equal(DiskCleanup.NoFile, result[0].Context.Disk!.Cleanup);
    }

    [Fact]
    public async Task CleanupFailureIsVisibleInBothResults()
    {
        var file = new FakeFile { Fault = "cleanup" };
        Assert.All(await Run(file), r => Assert.Equal(DiskCleanup.Failed, r.Context.Disk!.Cleanup));
    }

    private static Task<BenchmarkResult[]> Run(FakeFile file, CancellationToken token = default) =>
        new DiskBenchmark("test", file.Clock, () => new(), null).MeasureAsync(Target(), file, 0, null, token);

    private sealed class Clock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    private sealed class FakeFile : MemoryStream, IDiskFile
    {
        public Clock Clock { get; } = new();
        public int Writes { get; private set; }
        public int Reads { get; private set; }
        public int VerificationCorruptionOffset { get; init; } = -1;
        public string? Fault { get; init; }
        public Action? Cancel { get; init; }
        public bool ClosedBeforeCleanup { get; private set; }
        public bool CreateCalled { get; private set; }
        public Stream Create()
        {
            CreateCalled = true;
            if (Fault == "collision") throw new IOException("File already exists");
            return this;
        }
        public (int Logical, int Physical) Sectors(Stream stream) => (512, Fault == "sector" ? 520 : 4096);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            Writes++;
            Clock.Seconds += Fault == "timeout" ? 120 : 1;
            if (Writes == 3)
            {
                if (Fault == "write") throw new IOException();
                Cancel?.Invoke();
            }
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            Clock.Seconds += Reads / 2 + 1;
            int count = Read(buffer.Span);
            if (++Reads <= 6) buffer.Span[0] ^= 1;
            else
            {
                if (Fault == "verify-timeout") Clock.Seconds += 120;
                if (VerificationCorruptionOffset >= 0) buffer.Span[VerificationCorruptionOffset] ^= 1;
            }
            return ValueTask.FromResult(count);
        }

        public DiskCleanup Cleanup()
        {
            ClosedBeforeCleanup = !CanWrite;
            if (Fault == "collision") return DiskCleanup.NoFile;
            if (Fault == "cleanup") throw new IOException();
            return DiskCleanup.Removed;
        }
    }
}
