using System.Runtime.CompilerServices;
using LaptopDiagnostics.Contracts;

[assembly: InternalsVisibleTo("LaptopDiagnostics.Agent.Tests")]

namespace LaptopDiagnostics.Agent.Core.Benchmarks;

internal sealed record BenchmarkMethod(string Id, string Version, string Unit, int MinimumValid = Protocol.Required);

internal static class Protocol
{
    internal const int Trials = 5, Required = 3;
    internal static readonly TimeSpan Warmup = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(3);
    internal static readonly BenchmarkMethod CpuSingle = new("CPU-ST", "2.0", "units/s");
    internal static readonly BenchmarkMethod RamIntegrity = new("RAM-INT", "1.0", "B");
    internal static readonly BenchmarkMethod[] Methods =
    [
        CpuSingle,
        new("CPU-MT", "2.0", "units/s"),
        new("RAM-BW-READ", "1.0", "GB/s"),
        new("RAM-BW-WRITE", "1.0", "GB/s"),
        new("RAM-BW-COPY", "1.0", "GB/s"),
        RamIntegrity
    ];
}

internal sealed class BenchmarkRun(BenchmarkMethod method, BenchmarkContext context)
{
    internal List<BenchmarkTrial> Trials { get; } = [];
    internal List<PatternCheck> Checks { get; } = [];
    internal KernelTimes? Timings { get; set; }
    internal BenchmarkContext Context { get; set; } = context;

    internal BenchmarkResult Finish(BenchmarkStatus status = BenchmarkStatus.Completed, BenchmarkReason? reason = null)
    {
        bool integrity = method == Protocol.RamIntegrity;
        var values = Trials.Where(t => t.Valid).Select(t => t.Value).Order().ToArray();
        double? median = null;
        if (!integrity && status == BenchmarkStatus.Completed)
        {
            if (values.Length < method.MinimumValid)
            {
                status = BenchmarkStatus.Failed;
                reason = BenchmarkReason.TooFewValidTrials;
            }
            else
                median = (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;
        }
        return new(method.Id, method.Version, method.Unit,
            Context, status, reason, Trials.ToArray(), median, values.Length == 0 ? null : values[0],
            values.Length == 0 ? null : values[^1], Timings, integrity ? Checks.ToArray() : null);
    }
}

internal static class Workers
{
    // All workers are parked before the shared start. Ignore thread setup and Join overhead.
    internal static TimeSpan Run(int count, TimeProvider clock, Action<int, long> body, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var ready = new CountdownEvent(count);
        using var gate = new ManualResetEventSlim();
        var ends = new long[count];
        var threads = new List<Thread>(count);
        long start = 0;
        Exception? error = null;
        bool started = false;
        try
        {
            for (int i = 0; i < count; i++)
            {
                int index = i;
                var worker = new Thread(() =>
                {
                    ready.Signal();
                    gate.Wait();
                    if (!started) return;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        body(index, start);
                        ends[index] = clock.GetTimestamp();
                    }
                    catch (Exception ex) { Interlocked.CompareExchange(ref error, ex, null); }
                }) { IsBackground = true };
                worker.Start();
                threads.Add(worker);
            }
            ready.Wait(token);
            started = true;
            start = clock.GetTimestamp();
        }
        finally
        {
            gate.Set();
            foreach (var thread in threads) thread.Join();
        }
        token.ThrowIfCancellationRequested();
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        return clock.GetElapsedTime(start, ends.Max());
    }

    internal static BenchmarkTrial Cpu(ICpuWork[] work, TimeProvider clock, bool warmup, CancellationToken token)
    {
        var window = warmup ? Protocol.Warmup : Protocol.Window;
        var completed = new long[work.Length];
        var invalid = new bool[work.Length];
        var elapsed = Run(work.Length, clock, (index, start) =>
        {
            long units = 0;
            while (clock.GetElapsedTime(start) < window)
            {
                token.ThrowIfCancellationRequested();
                if (!work[index].Execute(warmup))
                {
                    invalid[index] = true;
                    break;
                }
                units++;
            }
            completed[index] = units;
        }, token);
        return new(completed.Sum() / elapsed.TotalSeconds, elapsed,
            invalid.Any(v => v) ? BenchmarkReason.ChecksumMismatch : null);
    }
}
