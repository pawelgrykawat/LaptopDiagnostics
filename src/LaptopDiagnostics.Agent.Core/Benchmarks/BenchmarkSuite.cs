using System.Runtime.Versioning;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core.Benchmarks;

public sealed record BenchmarkProgress(string Method, int Step, int Total, double Percent)
{
    public bool IsVerification { get; init; }
}

public sealed class BenchmarkSuite
{
    private readonly string agentVersion;
    private readonly TimeProvider clock;
    private readonly Func<PowerSnapshot> power;
    private readonly Func<ulong> available;
    private readonly Func<int, long[]> allocate;
    private readonly Func<CancellationToken, Task<IReadOnlyList<HardwareReading<double>>>> temperatures;
    private readonly Func<ICpuWork> cpu;
    private readonly int processors;

    [SupportedOSPlatform("windows")]
    public BenchmarkSuite(string agentVersion, ThermalReader reader)
        : this(agentVersion, TimeProvider.System, WindowsConditions.Power, WindowsConditions.Available,
            RamWork.Allocate, reader.SnapshotAsync, () => new CpuWork(TimeProvider.System), Environment.ProcessorCount) { }

    internal BenchmarkSuite(string version, TimeProvider clock, Func<PowerSnapshot> power, Func<ulong> available,
        Func<int, long[]> allocate, Func<CancellationToken, Task<IReadOnlyList<HardwareReading<double>>>> temperatures,
        Func<ICpuWork> cpu, int processors)
    {
        agentVersion = version;
        this.clock = clock;
        this.power = power;
        this.available = available;
        this.allocate = allocate;
        this.temperatures = temperatures;
        this.cpu = cpu;
        this.processors = processors;
    }

    public Task<IReadOnlyList<BenchmarkResult>> RunAsync(IProgress<BenchmarkProgress>? progress, CancellationToken token) =>
        Task.Run(() => ExecuteAsync(progress, token));

    private async Task<IReadOnlyList<BenchmarkResult>> ExecuteAsync(IProgress<BenchmarkProgress>? progress, CancellationToken token)
    {
        var results = new List<BenchmarkResult>();
        RamWork? memory = null;
        int? size = null;
        BenchmarkReason? memoryFailure = null;
        try
        {
            foreach (var definition in Protocol.Methods)
            {
                string method = definition.Id;
                bool isCpu = method.StartsWith("CPU-");
                bool integrity = method == "RAM-INT";
                int threads = method == "CPU-ST" || integrity ? 1 : processors;
                int steps = integrity ? 4 : Protocol.Trials;
                void Report(int step) => progress?.Report(new(method, step, steps,
                    100d * (results.Count + (double)step / (steps + 1)) / Protocol.Methods.Length));

                var run = new BenchmarkRun(definition, new(clock.GetUtcNow(), agentVersion, threads, size, new(), [], []));
                try
                {
                    token.ThrowIfCancellationRequested();
                    Report(0);
                    var before = await temperatures(token).ConfigureAwait(false);
                    PowerSnapshot supply;
                    try { supply = power(); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { supply = new(); }
                    run.Context = run.Context with { Power = supply, Before = before };
                    token.ThrowIfCancellationRequested();
                    BenchmarkReason? reason = null;
                    if (isCpu)
                        reason = MeasureCpu(run, Report, token);
                    else
                    {
                        if (size == null)
                        {
                            size = RamWork.Size(available());
                            run.Context = run.Context with { BufferBytes = size };
                            if (size == 0) memoryFailure = BenchmarkReason.InsufficientMemory;
                            else
                            {
                                try
                                {
                                    memory = CreateMemory(size.Value);
                                    memory.Touch(token);
                                }
                                catch (OutOfMemoryException) { memoryFailure = BenchmarkReason.AllocationFailure; }
                            }
                        }
                        reason = memoryFailure;
                        if (reason == null)
                            MeasureRam(memory!, method, run, Report, token);
                    }

                    var after = await temperatures(token).ConfigureAwait(false);
                    run.Context = run.Context with { After = after };
                    results.Add(run.Finish(reason switch
                    {
                        null => BenchmarkStatus.Completed,
                        BenchmarkReason.InsufficientMemory => BenchmarkStatus.Skipped,
                        _ => BenchmarkStatus.Failed
                    }, reason));
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    results.Add(run.Finish(BenchmarkStatus.Cancelled));
                }
                catch (Exception ex)
                {
                    results.Add(run.Finish(BenchmarkStatus.Failed, ex is OutOfMemoryException
                        ? BenchmarkReason.AllocationFailure : BenchmarkReason.ExecutionError));
                }
            }
        }
        finally
        {
            if (memory != null)
            {
                memory.Release();
                memory = null;
                // POH is collected with gen 2. Ask the runtime to return unused committed
                // pages once after the RAM section (also on cancellation), never during a trial.
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
        }
        return results;
    }

    // Keep the raw array out of the async state machine, including Debug temporaries.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private RamWork CreateMemory(int bytes) => new(allocate(bytes));

    private BenchmarkReason? MeasureCpu(BenchmarkRun run, Action<int> report, CancellationToken token)
    {
        var work = Enumerable.Range(0, run.Context.Threads).Select(_ => cpu()).ToArray();
        if (!Workers.Cpu(work, clock, true, token).Valid) return BenchmarkReason.ChecksumMismatch;
        var times = work.Select(w => w.Timings).ToArray();
        run.Timings = new(times.Average(t => t.IntegerMs), times.Average(t => t.MandelbrotMs), times.Average(t => t.SortMs));
        for (int i = 1; i <= Protocol.Trials; i++)
        {
            report(i);
            run.Trials.Add(Workers.Cpu(work, clock, false, token));
        }
        return null;
    }

    private void MeasureRam(RamWork memory, string method, BenchmarkRun run, Action<int> report, CancellationToken token)
    {
        if (method == "RAM-INT")
        {
            foreach (var pattern in Enum.GetValues<MemoryPattern>())
            {
                token.ThrowIfCancellationRequested();
                report(run.Checks.Count + 1);
                run.Checks.Add(memory.Check(pattern, clock, token));
            }
            return;
        }

        memory.Pass(method, processors, clock, token);
        for (int i = 1; i <= Protocol.Trials; i++)
        {
            report(i);
            run.Trials.Add(memory.Pass(method, processors, clock, token));
        }
    }
}
