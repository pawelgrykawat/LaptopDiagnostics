using System.Runtime.CompilerServices;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core.Benchmarks;

internal interface ICpuWork
{
    bool Execute(bool warmup);
    KernelTimes Timings { get; }
}

internal sealed class CpuWork(TimeProvider clock) : ICpuWork
{
    private const ulong Seed = 0x9E3779B97F4A7C15UL;
    private const ulong Offset = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;
    private const int IntegerPasses = 64;
    private const int MandelbrotSide = 256;
    private const int SortLength = 122880;
    // Independent v2.0 reference values for this exact workload.
    private const ulong ExpectedInteger = 0xB1EE5E0CCBDB9D09UL;
    private const int ExpectedMandelbrot = 4608330;
    private const ulong ExpectedSort = 0x9D79740B06923C84UL;
    private readonly byte[] bytes = new byte[65536];
    private readonly uint[] words = new uint[SortLength];
    private double integer, mandelbrot, sorting;
    private int count;

    public KernelTimes Timings => count == 0 ? new(0, 0, 0) : new(integer / count, mandelbrot / count, sorting / count);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool Execute(bool warmup)
    {
        long start = warmup ? clock.GetTimestamp() : 0;
        ulong a = Integer();
        long first = warmup ? clock.GetTimestamp() : 0;
        int b = Mandelbrot();
        long second = warmup ? clock.GetTimestamp() : 0;
        ulong c = Sort();
        if (warmup)
        {
            long end = clock.GetTimestamp();
            integer += clock.GetElapsedTime(start, first).TotalMilliseconds;
            mandelbrot += clock.GetElapsedTime(first, second).TotalMilliseconds;
            sorting += clock.GetElapsedTime(second, end).TotalMilliseconds;
            count++;
        }
        return a == ExpectedInteger && b == ExpectedMandelbrot && c == ExpectedSort;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Next(ref ulong state)
    {
        state ^= state >> 12;
        state ^= state << 25;
        state ^= state >> 27;
        return unchecked(state * 2685821657736338717UL);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal ulong Integer()
    {
        ulong state = Seed, hash = Offset;
        for (int pass = 0; pass < IntegerPasses; pass++)
        {
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)Next(ref state);
            foreach (byte value in bytes) hash = unchecked((hash ^ value) * Prime);
        }
        return hash;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static int Mandelbrot()
    {
        const int side = MandelbrotSide;
        int sum = 0;
        for (int j = 0; j < side; j++)
        for (int i = 0; i < side; i++)
        {
            double x = 0, y = 0, cx = i * 3d / side - 2, cy = j * 2d / side - 1;
            int k = 0;
            while (k < 256 && x * x + y * y <= 4)
            {
                double next = x * x - y * y + cx;
                y = 2 * x * y + cy;
                x = next;
                k++;
            }
            sum += k;
        }
        return sum;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal ulong Sort()
    {
        ulong state = Seed, hash = Offset;
        for (int i = 0; i < words.Length; i++) words[i] = (uint)Next(ref state);
        for (int root = words.Length / 2 - 1; root >= 0; root--) Sift(root, words.Length);
        for (int end = words.Length - 1; end > 0; end--)
        {
            (words[0], words[end]) = (words[end], words[0]);
            Sift(0, end);
        }
        foreach (uint value in words) hash = unchecked((hash ^ value) * Prime);
        return hash;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Sift(int root, int end)
    {
        while (2 * root + 1 < end)
        {
            int child = 2 * root + 1;
            if (child + 1 < end && words[child + 1] > words[child]) child++;
            if (words[root] >= words[child]) break;
            (words[root], words[child]) = (words[child], words[root]);
            root = child;
        }
    }
}
