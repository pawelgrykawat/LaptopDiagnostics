using LaptopDiagnostics.Agent.Core.Benchmarks;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Tests;

public sealed class BenchmarkTests
{
    [Fact]
    public void ReferenceKernelsMatchVersionTwo()
    {
        var cpu = new CpuWork(TimeProvider.System);
        Assert.Equal(0xB1EE5E0CCBDB9D09UL, cpu.Integer());
        Assert.Equal(4608330, CpuWork.Mandelbrot());
        Assert.Equal(0x9D79740B06923C84UL, cpu.Sort());
        Assert.True(cpu.Execute(false));
    }

    [Fact]
    public void CalculatesKernelSharesFromWarmupClockOnly()
    {
        var clock = new WarmupClock(100, 108, 120, 130, 200, 212, 224, 234);
        var cpu = new CpuWork(clock);
        Assert.Null(cpu.Timings.IntegerShare);
        Assert.True(cpu.Execute(warmup: true));
        Assert.True(cpu.Execute(warmup: false));
        Assert.True(cpu.Execute(warmup: true));

        var times = cpu.Timings;
        Assert.Equal(new KernelTimes(10, 12, 10), times);
        Assert.Equal(32, times.TotalMs);
        Assert.Equal(0.3125, times.IntegerShare);
        Assert.Equal(0.375, times.MandelbrotShare);
        Assert.Equal(0.3125, times.SortShare);
    }

    [Theory]
    [InlineData("961cc777-2547-4f9d-8174-7d86181b8a7a", PowerMode.BestEfficiency)]
    [InlineData("00000000-0000-0000-0000-000000000000", PowerMode.Balanced)]
    [InlineData("ded574b5-45a0-4f42-8737-46345c09c238", PowerMode.BestPerformance)]
    [InlineData("11111111-2222-3333-4444-555555555555", PowerMode.Unknown)]
    public void PreservesReportedOverlayAndClassifiesKnownModes(string guid, PowerMode mode)
    {
        Guid expected = Guid.Parse(guid);
        Guid? actual = PowerOverlay.Read((out Guid scheme) => { scheme = expected; return 0; });
        Assert.Equal(expected, actual);
        Assert.Equal(mode, PowerOverlay.Classify(actual!.Value));
    }

    [Fact]
    public void UnavailableOverlayApiProducesMissingData()
    {
        Assert.Null(PowerOverlay.Read((out Guid _) => throw new EntryPointNotFoundException()));
        Assert.Null(PowerOverlay.Read((out Guid _) => throw new DllNotFoundException()));
        Assert.Null(PowerOverlay.Read((out Guid scheme) => { scheme = Guid.Empty; return 50; }));
    }

    [Fact]
    public void CpuAndRamHaveIndependentMethodVersions()
    {
        Assert.Equal(
            ["CPU-ST:2.0", "CPU-MT:2.0", "RAM-BW-READ:1.0", "RAM-BW-WRITE:1.0", "RAM-BW-COPY:1.0", "RAM-INT:1.0"],
            Protocol.Methods.Select(method => new BenchmarkRun(method, NewRun().Context).Finish())
                .Select(result => $"{result.MethodId}:{result.MethodVersion}"));
    }

    [Theory]
    [InlineData(3, 5, 1.2)]
    [InlineData(4, 6, 8d / 6)]
    [InlineData(5, 7, 18d / 7)]
    public void UsesOnlyValidTrials(int count, double median, double spread)
    {
        var run = NewRun();
        foreach (var value in new[] { 7, 1, 5, 9, 19 }.Take(count))
            run.Trials.Add(new(value, TimeSpan.FromSeconds(3)));
        if (count < 5) run.Trials.Add(new(1000, TimeSpan.Zero, BenchmarkReason.ChecksumMismatch));
        var result = run.Finish();
        Assert.Equal(count, result.ValidTrials);
        Assert.Equal(median, result.Median);
        Assert.Equal(1d, result.Min);
        Assert.Equal(count == 3 ? 7d : count == 4 ? 9d : 19d, result.Max);
        Assert.Equal(spread, result.RelativeSpread);
    }

    [Fact]
    public void TwoValidAttemptsAreInsufficient()
    {
        var run = NewRun();
        run.Trials.AddRange([new(1, TimeSpan.FromSeconds(3)), new(2, TimeSpan.FromSeconds(3))]);
        var result = run.Finish();
        Assert.Equal(BenchmarkStatus.Failed, result.Status);
        Assert.Equal(BenchmarkReason.TooFewValidTrials, result.Reason);
        Assert.Null(result.Median);
        Assert.Null(result.RelativeSpread);
    }

    [Fact]
    public void MtUsesLatestWorkerAndIncludesWholeUnitsBeyondDeadline()
    {
        using var clock = new FakeClock();
        var result = Workers.Cpu([new FakeWork(clock, 1100), new FakeWork(clock, 1600)], clock, false, default);
        Assert.Equal(TimeSpan.FromMilliseconds(3300), result.Elapsed);
        Assert.Equal(5d / 3.3, result.Value, 10);
    }

    [Fact]
    public void FailedChecksumRejectsTheWholeTrial()
    {
        using var clock = new FakeClock();
        var result = Workers.Cpu([new FakeWork(clock, 1000), new FakeWork(clock, 2000, valid: false)], clock, false, default);
        Assert.False(result.Valid);
        Assert.Equal(BenchmarkReason.ChecksumMismatch, result.Rejection);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(268435455, 0)]
    [InlineData(268435456, 67108864)]
    [InlineData(268435519, 67108864)]
    [InlineData(536870912, 134217728)]
    [InlineData(2147483648L, 536870912)]
    [InlineData(8589934592L, 536870912)]
    public void MemoryLimits(long available, int expected) => Assert.Equal(expected, RamWork.Size((ulong)available));

    [Theory]
    [InlineData(MemoryPattern.Zero)]
    [InlineData(MemoryPattern.Ones)]
    [InlineData(MemoryPattern.Alternating)]
    [InlineData(MemoryPattern.Address)]
    public void DetectsEachDamagedWordAndLimitsOffsets(MemoryPattern pattern)
    {
        using var clock = new FakeClock();
        var work = new RamWork(new long[32]);
        var check = work.Check(pattern, clock, default, words =>
        {
            for (int i = 1; i < 13; i++) words[i] ^= 1;
        });
        Assert.Equal(12, check.Mismatches);
        Assert.Equal(256, check.CheckedBytes);
        Assert.Equal(Enumerable.Range(1, 10).Select(i => 8L * i), check.FirstByteOffsets);
        var run = new BenchmarkRun(Protocol.RamIntegrity, NewRun().Context);
        run.Checks.Add(check);
        Assert.Equal(BenchmarkStatus.Completed, run.Finish().Status);
        Assert.Equal(0, work.Check(pattern, clock, default).Mismatches);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelsInsideCpuWork(bool duringWarmup)
    {
        using var clock = new FakeClock();
        using var cts = new CancellationTokenSource();
        var suite = Suite(clock, () => new FakeWork(clock, 1000, onUnit: warm =>
        {
            if (warm == duringWarmup) cts.Cancel();
        }));
        var results = await suite.RunAsync(null, cts.Token);
        Assert.Equal(6, results.Count);
        Assert.All(results, result => Assert.Equal(BenchmarkStatus.Cancelled, result.Status));
        Assert.Equal(duringWarmup, results[0].Warmup == null);
    }

    [Fact]
    public async Task PinnedBufferIsReclaimedAndMissingPowerDoesNotInvalidateResults()
    {
        using var clock = new FakeClock(1);
        WeakReference? reference = null;
        long[] AllocateSmallBuffer(int size)
        {
            Assert.Equal(64 * 1024 * 1024, size);
            long[] words = RamWork.Allocate(8192);
            reference = new WeakReference(words);
            return words;
        }
        var suite = new BenchmarkSuite("test", clock, () => throw new InvalidOperationException(),
            () => 256UL << 20, AllocateSmallBuffer, _ => Task.FromResult<IReadOnlyList<HardwareReading<double>>>([]),
            () => new FakeWork(clock, 1000), 1);
        var results = await suite.RunAsync(null, default);
        Assert.All(results, result => Assert.Equal(BenchmarkStatus.Completed, result.Status));
        Assert.All(results.Skip(2).Take(3), result =>
        {
            Assert.Equal(5, result.ValidTrials);
            Assert.True(result.Median > 0 && double.IsFinite(result.Median.Value));
        });
        Assert.Equal(results[2].Median / 2, results[4].Median);
        Assert.Equal(4, results.Last().Checks!.Count);
        Assert.NotNull(reference);
        Assert.False(reference.IsAlive);
    }

    [Fact]
    public async Task KeepsCompletedMethodWhenCancelledBetweenMethods()
    {
        using var clock = new FakeClock();
        using var cts = new CancellationTokenSource();
        var suite = Suite(clock, () => new FakeWork(clock, 1000));
        var results = await suite.RunAsync(new CancelAtMt(cts), cts.Token);
        Assert.Equal(BenchmarkStatus.Completed, results[0].Status);
        Assert.Equal(5, results[0].ValidTrials);
        Assert.Equal(1d, results[0].Median);
        Assert.All(results.Skip(1), result => Assert.Equal(BenchmarkStatus.Cancelled, result.Status));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnknownPowerDoesNotBlockCpuAndRamFailuresAreExplicit(bool noMemory)
    {
        using var clock = new FakeClock();
        var suite = Suite(clock, () => new FakeWork(clock, 1000), noMemory ? 0UL : 1UL << 30);
        var results = await suite.RunAsync(null, default);
        Assert.All(results.Take(2), result =>
        {
            Assert.Null(result.Context.Power.ACLineStatus);
            Assert.Equal(BenchmarkStatus.Completed, result.Status);
        });
        Assert.All(results.Skip(2), result =>
        {
            Assert.Equal(noMemory ? BenchmarkStatus.Skipped : BenchmarkStatus.Failed, result.Status);
            Assert.Equal(noMemory ? BenchmarkReason.InsufficientMemory : BenchmarkReason.AllocationFailure, result.Reason);
            Assert.Null(result.Median);
        });
    }

    private static BenchmarkRun NewRun() => new(Protocol.CpuSingle, new(DateTimeOffset.UnixEpoch, "test", 1, null, new(), [], []));

    private sealed class WarmupClock(params long[] timestamps) : TimeProvider
    {
        private readonly Queue<long> values = new(timestamps);
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => values.Dequeue();
    }

    private static BenchmarkSuite Suite(FakeClock clock, Func<ICpuWork> work, ulong available = 0) =>
        new("test", clock, () => new(), () => available, _ => throw new OutOfMemoryException(),
            _ => Task.FromResult<IReadOnlyList<HardwareReading<double>>>([]), work, 2);

    private sealed class CancelAtMt(CancellationTokenSource cts) : IProgress<BenchmarkProgress>
    {
        public void Report(BenchmarkProgress value)
        {
            if (value.Method == "CPU-MT") cts.Cancel();
        }
    }

    private sealed class FakeClock(int tick = 0) : TimeProvider, IDisposable
    {
        private readonly ThreadLocal<long> ticks = new();
        private long shared;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => tick == 0 ? ticks.Value : Interlocked.Add(ref shared, tick);
        internal void Advance(int milliseconds)
        {
            if (tick == 0) ticks.Value += milliseconds;
            else Interlocked.Add(ref shared, milliseconds);
        }
        public void Dispose() => ticks.Dispose();
    }

    private sealed class FakeWork(FakeClock clock, int duration, bool valid = true, Action<bool>? onUnit = null) : ICpuWork
    {
        public KernelTimes Timings => new(1, 2, 3);

        public bool Execute(bool warmup)
        {
            onUnit?.Invoke(warmup);
            clock.Advance(duration);
            return valid;
        }
    }
}
