using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;

namespace LaptopDiagnostics.UnitTests;

public sealed class DeviceHistoryTests
{
    [Fact]
    public void MaskDoesNotRevealShortIdentifier()
    {
        Assert.Equal("••••1234", DeviceHistory.Mask("SYNTHETIC1234"));
        Assert.Equal("••••", DeviceHistory.Mask("1234"));
        Assert.Equal("—", DeviceHistory.Mask(null));
    }

    [Fact]
    public void OnlyPendingUnassignedReportCanBeResolvedWithReason()
    {
        Assert.True(DeviceHistory.CanAssign(AssignmentStatus.PendingIdentification, null, "Test"));
        Assert.False(DeviceHistory.CanAssign(AssignmentStatus.PendingIdentification, null, " "));
        Assert.False(DeviceHistory.CanAssign(AssignmentStatus.PendingIdentification, Guid.NewGuid(), "Test"));
        Assert.False(DeviceHistory.CanAssign(AssignmentStatus.Assigned, null, "Test"));
    }

    [Fact]
    public void HistoryDetectsMemoryAndDiskChangesAndIgnoresOrder()
    {
        const string a = """{"role":"Internal","model":{"status":"Ok","value":"A"}}""";
        const string b = """{"role":"Internal","model":{"status":"Ok","value":"B"}}""";
        HardwareSnapshot Snapshot(int ram, string disks) => new()
            { RamBytes = (long)ram << 30, DisksJson = disks, GraphicsJson = "[]" };
        var first = Snapshot(8, $"[{a}]");
        var second = Snapshot(16, $"[{a},{b}]");
        var changes = DeviceHistory.Changes(first, second);
        Assert.Contains(new ComponentChange("RAM", "8 GiB", "16 GiB"), changes);
        Assert.Contains(new ComponentChange("Dyski", "A", "A, B"), changes);
        Assert.Empty(DeviceHistory.Changes(second, Snapshot(16, $"[{b},{a}]")));
    }

    [Fact]
    public void OnlyInternalDisksCountEvenInLegacySnapshots()
    {
        const string internalDisk = """{"role":"Internal","model":{"status":"Ok","value":"SSD"}}""";
        const string others = """
            {"role":"ExternalUsb","model":{"status":"Ok","value":"USB"}},
            {"role":"AgentDisk","model":{"status":"Ok","value":"Agent"}},
            {"role":"Undetermined","model":{"status":"Ok","value":"Other"}},
            {"model":{"status":"Ok","value":"Unknown"}}
            """;
        var old = new HardwareSnapshot { DisksJson = $"[{internalDisk},{others}]", GraphicsJson = "[]" };
        var current = new HardwareSnapshot { DisksJson = $"[{internalDisk}]", GraphicsJson = "[]" };
        Assert.Empty(DeviceHistory.Changes(old, current));
        using var doc = System.Text.Json.JsonDocument.Parse(old.DisksJson);
        Assert.Equal(current.DisksJson, DeviceHistory.InternalDisksJson(doc.RootElement));
    }
}
