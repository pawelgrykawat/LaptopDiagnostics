using System.Runtime.CompilerServices;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core.Benchmarks;

internal sealed class RamWork(long[] words)
{
    private long[] buffer = words;
    internal void Release() => buffer = [];

    private const int MiB = 1024 * 1024;
    private const int Chunk = 32768;
    private static long sink;

    internal static int Size(ulong available)
    {
        ulong bytes = Math.Min(512UL * MiB, available / 4);
        return bytes < 64UL * MiB ? 0 : (int)(bytes / 16 * 16);
    }

    internal static long[] Allocate(int bytes) => GC.AllocateUninitializedArray<long>(bytes / sizeof(long), pinned: true);

    internal void Touch(CancellationToken token)
    {
        for (int i = 0; i < buffer.Length; i += Chunk)
        {
            token.ThrowIfCancellationRequested();
            buffer.AsSpan(i, Math.Min(Chunk, buffer.Length - i)).Fill(1);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal BenchmarkTrial Pass(string method, int workers, TimeProvider clock, CancellationToken token)
    {
        int length = method == "RAM-BW-COPY" ? buffer.Length / 2 : buffer.Length;
        var sums = new long[workers];
        var elapsed = Workers.Run(workers, clock, (index, _) =>
        {
            int first = (int)((long)length * index / workers);
            int end = (int)((long)length * (index + 1) / workers);
            sums[index] = Process(method, first, end, token);
        }, token);
        Volatile.Write(ref sink, sums.Sum());
        return new(length * sizeof(long) / 1e9 / elapsed.TotalSeconds, elapsed);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private long Process(string method, int first, int end, CancellationToken token)
    {
        long sum = 0;
        for (int i = first; i < end; i += Chunk)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(Chunk, end - i);
            var span = buffer.AsSpan(i, count);
            switch (method)
            {
                case "RAM-BW-READ":
                    foreach (long word in span) sum += word;
                    break;
                case "RAM-BW-WRITE": span.Fill(42); break;
                case "RAM-BW-COPY": span.CopyTo(buffer.AsSpan(buffer.Length / 2 + i, count)); break;
                default: throw new ArgumentOutOfRangeException(nameof(method));
            }
        }
        return sum;
    }

    // Test obejmuje wyłącznie przydzielony bufor i NIE zastępuje MemTest86.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal PatternCheck Check(MemoryPattern pattern, TimeProvider clock, CancellationToken token,
        Action<long[]>? inject = null)
    {
        var offsets = new List<long>(10);
        long errors = 0;
        long start = clock.GetTimestamp();
        for (int i = 0; i < buffer.Length; i++)
        {
            if ((i & (Chunk - 1)) == 0) token.ThrowIfCancellationRequested();
            buffer[i] = Expected(pattern, i);
        }
        inject?.Invoke(buffer);
        for (int i = 0; i < buffer.Length; i++)
        {
            if ((i & (Chunk - 1)) == 0) token.ThrowIfCancellationRequested();
            if (buffer[i] == Expected(pattern, i)) continue;
            errors++;
            if (offsets.Count < 10) offsets.Add((long)i * sizeof(long));
        }
        return new(pattern, buffer.LongLength * sizeof(long), errors, offsets, clock.GetElapsedTime(start));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Expected(MemoryPattern pattern, int index) => pattern switch
    {
        MemoryPattern.Zero => 0,
        MemoryPattern.Ones => -1,
        MemoryPattern.Alternating => index % 2 == 0 ? unchecked((long)0xAAAAAAAAAAAAAAAA) : 0x5555555555555555,
        MemoryPattern.Address => index ^ 0x517CC1B727220A95L,
        _ => throw new ArgumentOutOfRangeException(nameof(pattern))
    };
}
