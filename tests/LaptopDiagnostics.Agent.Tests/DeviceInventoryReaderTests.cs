using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Tests;

public sealed class DeviceInventoryReaderTests
{
    [Fact]
    public async Task RequiredSingletonsFailWhenMissing()
    {
        var result = await ReadAsync();
        foreach (var reading in new[] { result.Device.Model, result.Identifiers.SerialNumber, result.Windows.Caption })
        {
            Assert.Equal(ReadingStatus.Failed, reading.Status);
            Assert.Equal(ReadingFailureReason.MissingInstance, reading.FailureReason);
        }

        Assert.Equal(ReadingStatus.NotAvailable, result.Identifiers.SmbiosUuid.Status);
    }

    [Fact]
    public async Task SingletonUsesFirstRowWithoutMerging()
    {
        var result = await ReadAsync(
            ("Win32_ComputerSystem", [Row(("Model", "First")), Row(("Model", "Second"), ("Manufacturer", "Second maker"))]),
            ("Win32_BIOS", [Row(("SerialNumber", "SER-FIRST")), Row(("SerialNumber", "SER-SECOND"))]),
            ("Win32_OperatingSystem", [Row(("Caption", "Windows 10 Test")), Row(("Version", "10.0"))]));

        Assert.Equal("First", result.Device.Model.Value);
        Assert.Equal(ReadingStatus.NotAvailable, result.Device.Manufacturer.Status);
        Assert.Equal("SER-FIRST", result.Identifiers.SerialNumber.Value);
        Assert.Equal("Windows 10 Test", result.Windows.Caption.Value);
        Assert.Equal(ReadingStatus.NotAvailable, result.Windows.Version.Status);
    }

    [Theory]
    [InlineData("  System Serial Number ")]
    [InlineData("chassis serial number")]
    [InlineData("0123456789")]
    [InlineData("123456789")]
    [InlineData(" OEM ")]
    public async Task PlaceholderSerialKeepsRawValue(string raw)
    {
        var result = await ReadAsync(("Win32_BIOS", [Row(("SerialNumber", raw))]));
        Assert.Equal(ReadingStatus.NotAvailable, result.Identifiers.SerialNumber.Status);
        Assert.Equal(raw, result.Identifiers.SerialNumber.RawValue);
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("ffffffffffffffffffffffffffffffff")]
    [InlineData("03000200-0400-0500-0006-000700080009")]
    [InlineData("unknown")]
    [InlineData("malformed-uuid")]
    public async Task PlaceholderOrInvalidUuidKeepsRawValue(string raw)
    {
        var result = await ReadAsync(("Win32_ComputerSystemProduct", [Row(("UUID", raw))]));
        Assert.Equal(ReadingStatus.NotAvailable, result.Identifiers.SmbiosUuid.Status);
        Assert.Equal(raw, result.Identifiers.SmbiosUuid.RawValue);
    }

    [Fact]
    public async Task IdentifiersAreNormalizedIndependently()
    {
        var result = await ReadAsync(
            ("Win32_BIOS", [Row(("SerialNumber", " SYNTH-001 "))]),
            ("Win32_ComputerSystemProduct", [Row(("UUID", " {1234abcd-1234-4321-8123-567890abcdef} "))]));
        Assert.Equal("SYNTH-001", result.Identifiers.SerialNumber.Value);
        Assert.Equal("1234ABCD-1234-4321-8123-567890ABCDEF", result.Identifiers.SmbiosUuid.Value);
    }

    [Fact]
    public async Task AllProcessorsAreReadEvenWhenSomeFieldsAreMissing()
    {
        var result = await ReadAsync(("Win32_Processor",
            [Row(("Name", "  Example   CPU\tOne "), ("NumberOfCores", 8u), ("MaxClockSpeed", 3200u)),
             Row(("Name", "Example CPU Two"), ("NumberOfLogicalProcessors", (ushort)16))]));
        var cpus = result.Processors.Items;
        Assert.Equal(2, cpus.Count);
        Assert.Equal("Example CPU One", cpus[0].Name.Value);
        Assert.Equal(8, cpus[0].NumberOfCores.Value);
        Assert.Equal(3200, cpus[0].MaxClockSpeed.Value);
        Assert.Equal(ReadingStatus.NotAvailable, cpus[0].NumberOfLogicalProcessors.Status);
        Assert.Equal(16, cpus[1].NumberOfLogicalProcessors.Value);
    }

    [Fact]
    public async Task ModuleTotalAndSystemVisibleCapacityRemainSeparate()
    {
        var result = await ReadAsync(
            ("Win32_ComputerSystem", [Row(("TotalPhysicalMemory", 15UL << 30))]),
            ("Win32_PhysicalMemory",
                [Row(("Capacity", 8UL << 30), ("SMBIOSMemoryType", 26u), ("PartNumber", " TEST-1 ")),
                 Row(("Capacity", 8UL << 30), ("SMBIOSMemoryType", (ushort)35))]));
        Assert.Equal(2, result.Memory.Modules.Items.Count);
        Assert.Equal(16UL << 30, result.Memory.ModuleTotal.Value!.Bytes);
        Assert.Equal(15UL << 30, result.Memory.SystemVisible.Value!.Bytes);
        Assert.Equal(26, result.Memory.Modules.Items[0].SMBIOSMemoryType.Value);
        Assert.Equal("TEST-1", result.Memory.Modules.Items[0].PartNumber.Value);
        Assert.Equal(35, result.Memory.Modules.Items[1].SMBIOSMemoryType.Value);
        Assert.Null(result.Memory.PartialModuleTotal);
    }

    [Fact]
    public async Task PartialTotalDoesNotClaimCompleteCapacity()
    {
        var result = await ReadAsync(("Win32_PhysicalMemory",
            [Row(("Capacity", 8UL << 30), ("SMBIOSMemoryType", 250u)),
             Row(("SMBIOSMemoryType", 0u))]));
        Assert.Equal(ReadingStatus.NotAvailable, result.Memory.ModuleTotal.Status);
        Assert.Equal(8UL << 30, result.Memory.PartialModuleTotal!.Bytes);
        Assert.Equal(250, result.Memory.Modules.Items[0].SMBIOSMemoryType.Value);
        Assert.Equal("250", result.Memory.Modules.Items[0].SMBIOSMemoryType.RawValue);
        Assert.Equal(ReadingStatus.NotAvailable, result.Memory.Modules.Items[1].SMBIOSMemoryType.Status);
        Assert.Equal("0", result.Memory.Modules.Items[1].SMBIOSMemoryType.RawValue);
    }

    [Fact]
    public async Task EmptyModuleQueryIsNotAnError()
    {
        var memory = (await ReadAsync()).Memory;
        Assert.Empty(memory.Modules.Items);
        Assert.Null(memory.Modules.ErrorMessage);
        Assert.Equal(ReadingStatus.NotAvailable, memory.ModuleTotal.Status);
        Assert.Null(memory.PartialModuleTotal);
    }

    [Fact]
    public async Task OneQueryFailureAndOnePropertyFailureLeaveOtherSectionsAvailable()
    {
        var source = new FakeCim((name, _) => name switch
        {
            "Win32_BIOS" => throw new InvalidOperationException("Synthetic BIOS failure"),
            "Win32_OperatingSystem" => [Row(("Caption", "Windows test"))],
            "Win32_Processor" => [new CimRow(new Dictionary<string, CimProperty>
            {
                ["Name"] = new("Synthetic CPU"), ["Manufacturer"] = new(null, "Synthetic property failure")
            })],
            "Win32_PhysicalMemory" => [Row(("Capacity", 8UL << 30))],
            _ => []
        });
        var result = await new DeviceInventoryReader(source).ReadAsync();
        Assert.Equal(ReadingStatus.Failed, result.Identifiers.SerialNumber.Status);
        Assert.Equal("Windows test", result.Windows.Caption.Value);
        Assert.Equal("Synthetic CPU", result.Processors.Items[0].Name.Value);
        Assert.Equal(ReadingStatus.Failed, result.Processors.Items[0].Manufacturer.Status);
        Assert.Equal(ReadingStatus.Ok, result.Memory.ModuleTotal.Status);
    }

    [Fact]
    public async Task CancellationStopsLaterQueries()
    {
        using var cancellation = new CancellationTokenSource();
        var called = new List<string>();
        var source = new FakeCim((name, _) =>
        {
            called.Add(name);
            if (name == "Win32_OperatingSystem") cancellation.Cancel();
            return [];
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new DeviceInventoryReader(source).ReadAsync(cancellation.Token));
        Assert.Equal(["Win32_ComputerSystem", "Win32_BIOS", "Win32_ComputerSystemProduct", "Win32_OperatingSystem"], called);
    }

    [Fact]
    public void CapturePreservesCimValueTypes()
    {
        uint[] values = [1, 2];
        var row = CimRow.Capture(["Modules"], _ => values, CancellationToken.None);
        Assert.Same(values, row.Properties["Modules"].Value);
    }

    private static Task<DeviceInventory> ReadAsync(params (string Name, CimRow[] Rows)[] classes) =>
        new DeviceInventoryReader(new FakeCim((name, _) =>
            classes.SingleOrDefault(entry => entry.Name == name).Rows ?? [])).ReadAsync();

    private static CimRow Row(params (string Name, object? Value)[] properties) =>
        new(properties.ToDictionary(item => item.Name, item => new CimProperty(item.Value)));

    private sealed class FakeCim(Func<string, CancellationToken, IReadOnlyList<CimRow>> read) : ICimSource
    {
        public Task<IReadOnlyList<CimRow>> QueryAsync(string className, IReadOnlyList<string> properties, CancellationToken cancellationToken, string namespaceName = ICimSource.DefaultNamespace) =>
            Task.FromResult(read(className, cancellationToken));
    }
}
