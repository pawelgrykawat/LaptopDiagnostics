using System.Buffers.Binary;
using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Tests;

public sealed class DiagnosticTests
{
    [Fact]
    public void ParsesSmartPageWithWideCounters()
    {
        byte[] page = new byte[512];
        page[0] = 0x25;
        BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(1), 310);
        page[3] = 99;
        page[4] = 10;
        page[5] = 114;
        UInt128 wide = ((UInt128)1 << 78) + 99;
        int n = 0;
        foreach (var offset in new[] { 32, 48, 112, 128, 144, 160, 176 })
            BinaryPrimitives.WriteUInt128LittleEndian(page.AsSpan(offset), wide + (uint)n++);

        Assert.True(NvmeParser.Parse(page).TryGetValue(out var log));
        Assert.Equal(CriticalWarning.SpareLow | CriticalWarning.Reliability | CriticalWarning.PersistentMemory, log.Warning);
        Assert.Equal(36.85, log.Celsius.Value);
        Assert.Equal(99, log.Spare);
        Assert.Equal(10, log.SpareThreshold);
        Assert.Equal(114, log.Used);
        Assert.Equal(wide, log.Read.Count);
        Assert.Equal(wide * 512000, log.Read.Bytes);
        Assert.Equal(wide + 1, log.Written.Count);
        Assert.Equal(wide + 2, log.Cycles);
        Assert.Equal(wide + 3, log.Hours);
        Assert.Equal(wide + 4, log.UnsafeShutdowns);
        Assert.Equal(wide + 5, log.MediaErrors);
        Assert.Equal(wide + 6, log.ErrorEntries);
        Assert.Null(new DataUnits(UInt128.MaxValue).Bytes);
    }

    [Fact]
    public void RejectsTruncatedPageAndKeepsMissingTemperatureSeparate()
    {
        byte[] page = new byte[512];
        page[3] = 100;
        Assert.Equal(ReadingStatus.Failed, NvmeParser.Parse(page[..511]).Status);
        Assert.Equal(ReadingStatus.NotAvailable, NvmeParser.Parse(page).Value!.Celsius.Status);
    }

    [Fact]
    public void MapsNativeErrorsByCodeOnly()
    {
        Assert.Equal(ReadingStatus.AccessDenied, ReadingErrors.From<int>("test", new Win32Exception(5)).Status);
        Assert.Equal(ReadingStatus.Failed, ReadingErrors.From<int>("test", new Exception("Access denied")).Status);
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(ReadingStatus.AccessDenied, ReadingErrors.From<int>("test",
            new COMException("test", (int)ManagementStatus.AccessDenied)).Status);
        foreach (var status in new[] { ManagementStatus.NotSupported, ManagementStatus.InvalidClass })
        {
            var reading = ReadingErrors.From<int>("test", new COMException("test", (int)status));
            Assert.Equal(ReadingStatus.NotAvailable, reading.Status);
            Assert.Equal(NotAvailableReason.SourceNotSupported, reading.UnavailableReason);
        }
    }

    [Fact]
    public async Task JoinsByKeyAndKeepsUnmatchedBatteriesSeparate()
    {
        var fake = new Synthetic
        {
            ["BatteryStaticData"] = [Info("a", 100), Info("b", 200)],
            ["BatteryFullChargedCapacity"] = [Row("B", "FullChargedCapacity", 100u), Row("A", "FullChargedCapacity", 105u)],
            ["BatteryCycleCount"] = [Row("b", "CycleCount", 12u), Row("other", "CycleCount", 3u)]
        };
        var report = await new BatteryReader(fake).ReadAsync();
        Assert.Equal(3, report.Batteries.Count);
        var first = report.Batteries[0];
        Assert.Equal(105, first.Health.Value);
        Assert.Equal(ReadingStatus.Ok, first.Health.Status);
        Assert.Equal(ReadingQuality.Suspect, first.Health.Quality);
        Assert.Equal(QualityReason.OutOfRange, first.Health.QualityReason);
        Assert.Equal(ReadingStatus.NotAvailable, first.Cycles.Status);
        Assert.Equal(NotAvailableReason.NoInstance, first.Cycles.UnavailableReason);
        Assert.Equal(50, report.Batteries[1].Health.Value);
        Assert.True(report.Batteries[1].Cycles.TryGetValue(out var cycles));
        Assert.Equal(12, cycles);
        Assert.Equal(ReadingStatus.NotAvailable, report.Batteries[2].Design.Status);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 0x40000000)]
    [InlineData(100, null)]
    public async Task DoesNotGuessHealth(int design, int? flags)
    {
        var fake = new Synthetic
        {
            ["BatteryStaticData"] = [Info("a", (uint)design, (uint?)flags)],
            ["BatteryFullChargedCapacity"] = [Row("a", "FullChargedCapacity", 50u)]
        };
        Assert.Equal(ReadingStatus.NotAvailable, Assert.Single((await new BatteryReader(fake).ReadAsync()).Batteries).Health.Status);
    }

    [Fact]
    public async Task ZeroCyclesPreservesRawValueWithoutClaimingZeroUsage()
    {
        var source = new Synthetic { ["BatteryCycleCount"] = [Row("a", "CycleCount", 0u)] };
        var cycles = Assert.Single((await new BatteryReader(source).ReadAsync()).Batteries).Cycles;
        Assert.Equal(ReadingStatus.NotAvailable, cycles.Status);
        Assert.Equal(NotAvailableReason.CyclesNotReported, cycles.UnavailableReason);
        Assert.Equal("0", cycles.RawValue);
        Assert.False(cycles.TryGetValue(out _));
    }

    [Fact]
    public async Task ReadsPackedChemistryWithoutReadingSerialNumbers()
    {
        var fake = new Synthetic { ["BatteryStaticData"] = [Row("A", "Chemistry", 0x4E4F494Cu)] };
        var result = await new BatteryReader(fake).ReadAsync();
        Assert.Equal("LION", Assert.Single(result.Batteries).Chemistry.Value);
    }

    [Fact]
    public async Task NoBatteriesIsAnEmptyResult()
    {
        var result = await new BatteryReader(new Synthetic()).ReadAsync();
        Assert.Empty(result.Batteries);
        Assert.Empty(result.Problems);
    }

    [Theory]
    [InlineData(2900, 2900, QualityReason.ConstantOverSamples)]
    [InlineData(2900, 2901, QualityReason.None)]
    [InlineData(4000, 4001, QualityReason.OutOfRange)]
    public void ThermalQualityIsIndependentOfStatus(int first, int last, QualityReason expected)
    {
        var value = ThermalReader.Temperature("test", first, false);
        var samples = ThermalReader.MarkConstant([value, value, ThermalReader.Temperature("test", last, false)]);
        Assert.Equal(ReadingStatus.Ok, samples[0].Status);
        Assert.Equal(expected, samples[0].QualityReason);
        Assert.Equal(ThermalReader.Temperature("test", first / 10, true).Value, value.Value);
    }

    [Fact]
    public async Task CancellationInterruptsSamplingDelay()
    {
        using var cts = new CancellationTokenSource();
        var pending = new ThermalReader(new Synthetic()).ReadAsync(null, cts.Token);
        Assert.False(pending.IsCompleted);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Theory]
    [InlineData(7, DiskRole.ExternalUsb)]
    [InlineData(17, DiskRole.AgentDisk)]
    public async Task SkipsBothStorageAndSmart(int bus, DiskRole role)
    {
        var fake = new Synthetic();
        var result = await new DiskHealthReader(fake, fake).ReadAsync(Disk(bus, role));
        Assert.Equal(0, fake.Calls);
        Assert.Null(result.Smart);
        Assert.Equal(NotAvailableReason.Excluded, result.Storage.UnavailableReason);
    }

    [Theory]
    [InlineData(11, 2)]
    [InlineData(17, 3)]
    public async Task StorageDenialDoesNotDiscardSmart(int bus, int calls)
    {
        var fake = new Synthetic();
        var result = await new DiskHealthReader(fake, fake).ReadAsync(Disk(bus, DiskRole.Internal));
        Assert.Equal(calls, fake.Calls);
        Assert.Equal(ReadingStatus.AccessDenied, result.Storage.Status);
        if (bus == 17) Assert.Equal(ReadingStatus.Ok, result.Smart!.Status);
        else Assert.Null(result.Smart);
    }

    [Fact]
    public async Task UsesPhysicalDiskAssociationWhenDirectQueryWouldReturnNothing()
    {
        var fake = new Synthetic { Associated = [Row("example", "Wear", (byte)0)], Direct = [] };
        var result = await new DiskHealthReader(fake, fake).ReadAsync(Disk(17, DiskRole.Internal));
        Assert.Equal(1u, fake.RequestedDisk);
        Assert.Equal(2, fake.Calls);
        Assert.True(result.Storage.TryGetValue(out var fields));
        Assert.True(fields["Wear"].TryGetValue(out ulong wear));
        Assert.Equal(0UL, wear);
        Assert.Equal(ReadingStatus.NotAvailable, fields["Temperature"].Status);
    }

    [Theory]
    [InlineData(0, NotAvailableReason.NoInstance)]
    [InlineData(1, NotAvailableReason.EmptyCounters)]
    [InlineData(2, NotAvailableReason.AmbiguousInstance)]
    public async Task DistinguishesAbsentEmptyAndAmbiguousCounters(int count, NotAvailableReason reason)
    {
        var fake = new Synthetic { Associated = Enumerable.Repeat(Row("a", "Other", 2u), count).ToArray(), Direct = [] };
        var result = await new DiskHealthReader(fake, fake).ReadAsync(Disk(17, DiskRole.Internal));
        Assert.Equal(ReadingStatus.NotAvailable, result.Storage.Status);
        Assert.Equal(reason, result.Storage.UnavailableReason);
        Assert.Equal(ReadingStatus.Ok, result.Smart!.Status);
    }

    private static PhysicalDisk Disk(int bus, DiskRole role) => new(HardwareReading<string>.Ok("id", "1"),
        HardwareReading<string>.NotAvailable("name"), HardwareReading<string>.NotAvailable("model"),
        HardwareReading<int>.NotAvailable("media"), HardwareReading<int>.Ok("bus", bus),
        HardwareReading<MemoryCapacity>.NotAvailable("size"), HardwareReading<int>.Ok("state", 0), role);

    private static CimRow Info(string key, uint design, uint? flags = 0) =>
        new(new Dictionary<string, CimProperty> { ["InstanceName"] = new(key),
            ["DesignedCapacity"] = new(design), ["Capabilities"] = new(flags) });

    private static CimRow Row(string key, string field, object value) =>
        new(new Dictionary<string, CimProperty> { ["InstanceName"] = new(key), [field] = new(value) });

    private sealed class Synthetic : Dictionary<string, CimRow[]>, ICimSource, INvmeSource, IReliabilitySource
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<CimRow>> QueryAsync(string className, IReadOnlyList<string> properties,
            CancellationToken cancellationToken, string namespaceName = ICimSource.DefaultNamespace)
        {
            if (properties.Contains("SerialNumber")) throw new InvalidOperationException("Unexpected serial query");
            return Task.FromResult<IReadOnlyList<CimRow>>(TryGetValue(className, out var rows) ? rows : []);
        }

        public byte[] Read(uint disk)
        {
            Calls++;
            var bytes = new byte[512];
            bytes[3] = 100;
            return bytes;
        }

        public IReadOnlyList<CimRow> Associated { get; init; } = [];
        public IReadOnlyList<CimRow>? Direct { get; init; }
        public uint? RequestedDisk { get; private set; }

        public Task<IReadOnlyList<CimRow>> ReadAssociatedAsync(uint disk, IReadOnlyList<string> fields, CancellationToken token)
        {
            Calls++;
            RequestedDisk = disk;
            return Task.FromResult(Associated);
        }

        public Task<IReadOnlyList<CimRow>> ReadDirectAsync(uint disk, IReadOnlyList<string> fields, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(Direct ?? throw new Win32Exception(5));
        }
    }
}
