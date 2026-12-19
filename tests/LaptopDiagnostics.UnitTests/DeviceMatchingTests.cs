using LaptopDiagnostics.Domain;

namespace LaptopDiagnostics.UnitTests;

public sealed class DeviceMatchingTests
{
    private const string Uuid = "00000001-1234-4321-8123-123456789abc";
    private const string Other = "00000002-1234-4321-8123-123456789abc";

    private static Device Known(string? uuid, string? serial, string manufacturer = "Maker")
    {
        var device = new Device { Status = IdentificationStatus.Confirmed };
        foreach (var key in DeviceMatching.Keys(uuid, manufacturer, serial))
            device.Identifiers.Add(new() { Kind = key.Kind, Manufacturer = key.Manufacturer, Value = key.Value });
        return device;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("ffffffff-ffff-ffff-ffff-ffffffffffff")]
    [InlineData("03000200-0400-0500-0006-000700080009")]
    public void MissingOrPlaceholderUuidNeedsReview(string? uuid)
    {
        var keys = DeviceMatching.Keys(uuid, "Maker", " System Serial Number ");
        Assert.Empty(keys);
        Assert.Equal(MatchKind.PendingReview, DeviceMatching.Decide(keys, []).Kind);
    }

    [Theory]
    [InlineData(Uuid, "Serial-A", MatchKind.Existing)]
    [InlineData(Uuid, null, MatchKind.Existing)]
    [InlineData(null, " serial-a ", MatchKind.Existing)]
    [InlineData(Other, "Serial-A", MatchKind.PendingReview)]
    [InlineData(Uuid, "Serial-B", MatchKind.PendingReview)]
    [InlineData(Other, "Serial-B", MatchKind.New)]
    [InlineData(null, "Serial-B", MatchKind.New)]
    [InlineData(Other, null, MatchKind.New)]
    public void MatchesOnlyReliableIdentifiers(string? uuid, string? serial, MatchKind expected)
    {
        var keys = DeviceMatching.Keys(uuid, " maker ", serial);
        var match = DeviceMatching.Decide(keys, [Known(Uuid, "Serial-A")]);
        Assert.Equal(expected, match.Kind);
    }

    [Fact]
    public void SerialMustHaveMatchingManufacturer()
    {
        var device = Known(null, "Serial-A");
        Assert.Empty(DeviceMatching.Keys(null, "OEM", "Serial-A"));
        var keys = DeviceMatching.Keys(null, "Other maker", "Serial-A");
        Assert.Equal(MatchKind.New, DeviceMatching.Decide(keys, [device]).Kind);
    }

    [Fact]
    public void TwoDifferentOwnersRequireReview()
    {
        var keys = DeviceMatching.Keys(Uuid, "Maker", "Serial-B");
        var match = DeviceMatching.Decide(keys, [Known(Uuid, "Serial-A"), Known(Other, "Serial-B")]);
        Assert.Equal(MatchKind.PendingReview, match.Kind);
        Assert.Null(match.Device);
    }

    [Fact]
    public void CanAddMissingIdentifierButNotMatchUnconfirmedDevice()
    {
        var device = Known(Uuid, null);
        var keys = DeviceMatching.Keys(Uuid, "Maker", "Serial-B");
        Assert.Same(device, DeviceMatching.Decide(keys, [device]).Device);
        var pending = new Device { Status = IdentificationStatus.PendingReview };
        pending.Identifiers.AddRange(device.Identifiers);
        Assert.Equal(MatchKind.PendingReview, DeviceMatching.Decide(keys, [pending]).Kind);
    }
}
