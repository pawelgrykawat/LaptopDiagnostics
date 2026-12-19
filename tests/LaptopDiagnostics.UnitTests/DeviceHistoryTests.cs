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
        const string a = """{"model":{"status":"Ok","value":"A"}}""";
        const string b = """{"model":{"status":"Ok","value":"B"}}""";
        HardwareSnapshot Snapshot(int ram, string disks) => new()
            { RamBytes = (long)ram << 30, DisksJson = disks, GraphicsJson = "[]" };
        var first = Snapshot(8, $"[{a}]");
        var second = Snapshot(16, $"[{a},{b}]");
        var changes = DeviceHistory.Changes(first, second);
        Assert.Contains(new ComponentChange("RAM", "8 GiB", "16 GiB"), changes);
        Assert.Contains(new ComponentChange("Dyski", "A", "A, B"), changes);
        Assert.Empty(DeviceHistory.Changes(second, Snapshot(16, $"[{b},{a}]")));
    }
}
