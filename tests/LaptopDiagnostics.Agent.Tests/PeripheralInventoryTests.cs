using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Tests;

public sealed class PeripheralInventoryTests
{
    [Fact]
    public async Task NumericReadingsKeepTypesAndOnlyOkExposesAValue()
    {
        var source = new FakeCim
        {
            ["Win32_Processor"] = [Row(("NumberOfCores", 8u), ("MaxClockSpeed", 0u))],
            ["Win32_PhysicalMemory"] = [Row(("Capacity", 8UL << 30), ("Speed", 3200u), ("SMBIOSMemoryType", (ushort)26))]
        };
        var inventory = await Read(source);
        var cpu = Assert.Single(inventory.Processors.Items);
        Assert.True(cpu.NumberOfCores.TryGetValue(out int cores));
        Assert.Equal(8, cores);
        Assert.False(cpu.NumberOfLogicalProcessors.TryGetValue(out _));
        Assert.Equal(ReadingStatus.NotAvailable, cpu.MaxClockSpeed.Status);
        Assert.False(cpu.MaxClockSpeed.TryGetValue(out _));
        var ram = Assert.Single(inventory.Memory.Modules.Items);
        Assert.Equal(3200, ram.Speed.Value);
        Assert.Equal(26, ram.SMBIOSMemoryType.Value);
        Assert.Equal(8UL << 30, ram.Capacity.Value!.Bytes);
    }

    [Fact]
    public async Task GpuKeepsIntegratedDedicatedAndVirtualAdapters()
    {
        var source = new FakeCim
        {
            ["Win32_VideoController"] =
            [
                Gpu("Integrated", @"pci\synthetic-a"), Gpu("Dedicated", @"PCI\synthetic-b"),
                Gpu("Microsoft Basic Display Adapter", @"PCI\synthetic-c"), Gpu("Software adapter", @"ROOT\synthetic-d")
            ]
        };

        var items = (await Read(source)).Graphics.Items;
        Assert.Equal([GraphicsAdapterKind.Physical, GraphicsAdapterKind.Physical,
            GraphicsAdapterKind.VirtualOrSoftware, GraphicsAdapterKind.VirtualOrSoftware], items.Select(item => item.Kind));
        Assert.DoesNotContain("AdapterRAM", source.Requests.Single(request => request.Name == "Win32_VideoController").Properties);
    }

    [Fact]
    public async Task NoGpuInstancesIsAnEmptySuccessfulSection()
    {
        var graphics = (await Read(new())).Graphics;
        Assert.Empty(graphics.Items);
        Assert.Null(graphics.ErrorMessage);
        Assert.Equal(ReadingStatus.NotAvailable, graphics.Status);
    }

    [Fact]
    public async Task FindsUsbAgentDiskWithoutHidingOtherDisks()
    {
        var source = new FakeCim
        {
            ["MSFT_PhysicalDisk"] = [Disk("0", 17), Disk("1", 11), Disk("2", 7), Disk("3", 7)],
            ["MSFT_Partition"] = [Row(("DriveLetter", 'e'), ("DiskNumber", 2u))]
        };
        var result = (await Read(source, @"E:\folder\")).Disks;
        Assert.Equal(AgentDiskStatus.Identified, result.AgentDisk);
        Assert.Equal([DiskRole.Internal, DiskRole.Internal, DiskRole.AgentDisk, DiskRole.ExternalUsb],
            result.Disks.Items.Select(item => item.Role));
        Assert.All(source.Requests.Where(request => request.Name.StartsWith("MSFT_", StringComparison.Ordinal)),
            request => Assert.Equal(@"root\Microsoft\Windows\Storage", request.Namespace));
        Assert.DoesNotContain("SerialNumber", source.Requests.Single(request => request.Name == "MSFT_PhysicalDisk").Properties);
    }

    [Fact]
    public async Task UncIsNotApplicableAndDoesNotQueryPartitions()
    {
        var source = new FakeCim { ["MSFT_PhysicalDisk"] = [Disk("0", 7)] };
        var result = (await Read(source, @"\\server\share\agent\")).Disks;
        Assert.Equal(AgentDiskStatus.NotApplicable, result.AgentDisk);
        Assert.Equal(DiskRole.ExternalUsb, Assert.Single(result.Disks.Items).Role);
        Assert.Null(result.Disks.ErrorMessage);
        Assert.DoesNotContain(source.Requests, request => request.Name == "MSFT_Partition");
    }

    [Fact]
    public async Task MissingPartitionOrDeviceIdDoesNotFailDiskInventory()
    {
        var source = new FakeCim
        {
            ["MSFT_PhysicalDisk"] = [Disk("0", 11)],
            ["MSFT_Partition"] = [Row(("DriveLetter", "C"), ("DiskNumber", 8u))]
        };
        foreach (string path in new[] { @"E:\agent", @"C:\agent" })
        {
            var result = (await Read(source, path)).Disks;
            Assert.Equal(AgentDiskStatus.Undetermined, result.AgentDisk);
            Assert.Single(result.Disks.Items);
            Assert.Null(result.Disks.ErrorMessage);
        }
    }

    [Fact]
    public async Task DiskZeroCanBeMatchedAndStorageCodesKeepUnknownAndZero()
    {
        var source = new FakeCim
        {
            ["MSFT_PhysicalDisk"] = [Disk("0", 99, 88), Disk("1", 0, 0)],
            ["MSFT_Partition"] = [Row(("DriveLetter", "C"), ("DiskNumber", 0u))]
        };
        var result = (await Read(source, @"C:\agent")).Disks;
        var disks = result.Disks.Items;
        Assert.Equal(DiskRole.AgentDisk, disks[0].Role);
        Assert.Equal(99, disks[0].BusType.Value);
        Assert.Equal(88, disks[0].MediaType.Value);
        Assert.True(disks[1].MediaType.TryGetValue(out int media));
        Assert.Equal(0, media);
        Assert.True(disks[1].HealthStatus.TryGetValue(out int health));
        Assert.Equal(0, health);
        Assert.Equal(DiskRole.Undetermined, disks[1].Role);
    }

    [Fact]
    public async Task StorageExceptionIsIsolatedWithoutDiskDriveFallback()
    {
        var source = new FakeCim { StorageUnavailable = true, ["Win32_VideoController"] = [Gpu("Test", @"PCI\synthetic")] };
        var result = await Read(source);
        Assert.Equal("Synthetic storage failure", result.Disks.Disks.ErrorMessage);
        Assert.Equal(ReadingStatus.Failed, result.Disks.Disks.Status);
        Assert.Single(result.Graphics.Items);
        Assert.DoesNotContain(source.Requests, request => request.Name == "Win32_DiskDrive");
    }

    [Theory]
    [InlineData(7, true, DiskRole.AgentDisk)]
    [InlineData(7, false, DiskRole.ExternalUsb)]
    [InlineData(17, false, DiskRole.Internal)]
    [InlineData(11, false, DiskRole.Internal)]
    [InlineData(null, false, DiskRole.Undetermined)]
    public void ClassifiesDiskRoleWithoutCim(int? bus, bool agent, DiskRole expected) =>
        Assert.Equal(expected, DiskRoleClassifier.Classify(bus, agent));

    private static Task<DeviceInventory> Read(FakeCim source, string path = @"\\server\share\agent") =>
        new DeviceInventoryReader(source, path).ReadAsync();

    private static CimRow Gpu(string name, string pnp) => Row(("Name", name), ("PNPDeviceID", pnp));

    private static CimRow Disk(string id, ushort bus, ushort media = 4) =>
        Row(("DeviceId", id), ("BusType", bus), ("MediaType", media), ("HealthStatus", (ushort)0), ("Size", 480_000_000_000UL));

    private static CimRow Row(params (string Name, object Value)[] properties) =>
        new(properties.ToDictionary(item => item.Name, item => new CimProperty(item.Value)));

    private sealed class FakeCim : Dictionary<string, CimRow[]>, ICimSource
    {
        public bool StorageUnavailable { get; init; }
        public List<(string Name, string Namespace, IReadOnlyList<string> Properties)> Requests { get; } = [];

        public Task<IReadOnlyList<CimRow>> QueryAsync(string className, IReadOnlyList<string> properties,
            CancellationToken cancellationToken, string namespaceName = ICimSource.DefaultNamespace)
        {
            Requests.Add((className, namespaceName, properties));
            if (StorageUnavailable && namespaceName != ICimSource.DefaultNamespace)
                throw new InvalidOperationException("Synthetic storage failure");

            return Task.FromResult<IReadOnlyList<CimRow>>(TryGetValue(className, out var rows) ? rows : []);
        }
    }
}
