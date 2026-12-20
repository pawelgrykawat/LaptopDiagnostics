using System.Text.Json.Nodes;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using G = LaptopDiagnostics.Domain.TechnicalGrade;

namespace LaptopDiagnostics.UnitTests;

public sealed class AssessmentTests
{
    private static readonly CpuTest Cpu = new("CPU-ST", "2.0", "units/s", true, 100, true, 0);
    private static readonly DiskEvidence Good = new(true, 0, null, null);
    private static readonly AssessmentInput Standard = new(Guid.NewGuid(), [Good], [], [Cpu], 0, []);
    private static TechnicalAssessment Assess(AssessmentInput input, params CpuComparison[] comparisons) =>
        AssessmentRuleSet.Evaluate(input, comparisons, DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData(39.99, G.D)]
    [InlineData(40, G.C)]
    [InlineData(59.99, G.C)]
    [InlineData(60, G.B)]
    [InlineData(79.99, G.B)]
    [InlineData(80, G.A)]
    [InlineData(90, G.A)]
    [InlineData(100, G.A)]
    public void BatteryEdges(double value, G expected) =>
        Assert.Equal(expected, Assess(Standard with { Batteries = [new(false, value)] }).Grade);

    [Theory]
    [InlineData(49, G.A)]
    [InlineData(50, G.B)]
    [InlineData(79, G.B)]
    [InlineData(80, G.C)]
    [InlineData(99, G.C)]
    [InlineData(100, G.D)]
    [InlineData(130, G.D)]
    public void WearEdgesAndNvmePriority(int value, G expected)
    {
        var nvme = new DiskEvidence(true, null, new(0, (byte)value, 0), 250);
        Assert.Equal(expected, Assess(Standard with { Disks = [nvme] }).Grade);
        var sata = Assess(Standard with { Disks = [new(true, null, null, (ulong)value)] });
        Assert.Equal(expected, sata.Grade);
        Assert.Contains("niższa wiarygodność", Assert.Single(sata.Details.Notes));
    }

    [Theory]
    [InlineData(0, G.D, "SPARE")]
    [InlineData(1, G.A, "TEMP")]
    [InlineData(2, G.D, "RELIABILITY")]
    [InlineData(3, G.E, "READONLY")]
    [InlineData(4, G.D, "BACKUP")]
    public void CriticalWarningBits(int bit, G grade, string rule)
    {
        var result = Assess(Standard with { Disks = [new(true, null, new((byte)(1 << bit), 0, 0), null)] });
        Assert.Equal(grade, result.Grade);
        Assert.Equal("DISK-NVME-" + rule, Assert.Single(result.Details.Findings).RuleId);
    }

    [Fact]
    public void AbsentBatteryAndWarningsNeverPenalize()
    {
        Assert.Equal(G.A, Assess(Standard).Grade);
        var result = Assess(Standard with { Batteries = [new(false, 102)], EfficiencyMethods = ["CPU-MT"],
            Disks = [new(true, 1, null, null), new(false, 2, new(8, 100, 2), 90)] });
        Assert.Equal(G.A, result.Grade);
        Assert.Equal(3, result.Details.Findings.Count);
        Assert.All(result.Details.Findings, f => Assert.Equal(Impact.Warning, f.Impact));
        Assert.Empty(result.Details.Missing);
        Assert.Equal("nie oceniono", result.Details.VisualState);
    }

    [Fact]
    public void UnknownOrRelativeIsNotZeroHealth()
    {
        var result = Assess(Standard with
        {
            Batteries = [new(true, 25), new(null, null), new(false, 0), new(false, 25, false)],
            Disks = [new(true, 5, null, null), new(false, 0, null, null)], Cpu = []
        });
        Assert.Equal(G.Unverified, result.Grade);
        Assert.Empty(result.Details.Findings);
        Assert.Equal(6, result.Details.Missing.Count);
    }

    [Fact]
    public void WorstComponentAndCriticalEvidenceWinOverMissing()
    {
        var data = Standard with { Batteries = [new(false, 99), new(false, 41)], Disks = [Good, new(true, 0, null, 55)] };
        Assert.Equal(G.C, Assess(data).Grade);
        data = data with { Cpu = [] };
        Assert.Equal(G.Unverified, Assess(data).Grade);
        Assert.Equal(G.D, Assess(data with { Batteries = [new(false, 95), new(false, 30)] }).Grade);
        Assert.Equal(G.D, Assess(data with { Disks = [Good, new(true, 2, null, null)] }).Grade);
        var media = data with { Disks = [Good, new(true, 0, new(0, 0, UInt128.MaxValue), null)] };
        Assert.Equal(G.D, Assess(media).Grade);
        var ram = Assess(media with { RamMismatches = 1 });
        Assert.Equal(G.E, ram.Grade);
        Assert.Equal("RAM-INTEGRITY", ram.Details.Findings.First().RuleId);
        Assert.Single(ram.Details.Missing);
    }

    [Theory]
    [InlineData("CPU-ST")]
    [InlineData("CPU-MT")]
    public void RejectedCpuTrialWinsEvenIfTestFailed(string method)
    {
        var result = Assess(Standard with { Cpu = [Cpu with { Method = method, Completed = false, BadChecksums = 1 }] });
        Assert.Equal(G.E, result.Grade);
        Assert.Equal(method, Assert.Single(result.Details.Findings).Source);
    }

    private static ReferencePoint Point(double value) => new(Guid.NewGuid(), " Example  CPU ", "CPU-ST", "2.0", "units/s", value, true, true);

    [Fact]
    public void OneVotePerDeviceAndNoSelfComparison()
    {
        var own = Point(1);
        var peer = Point(20);
        ReferencePoint[] points = [own, peer, peer with { Score = 180 }, Point(50), Point(60), Point(120),
            Point(1) with { Method = "CPU-MT" }, Point(1) with { Version = "1.0" },
            Point(1) with { Unit = "seconds" }, Point(1) with { Cpu = "Other" },
            Point(1) with { OnAc = false }, Point(1) with { Completed = false }];
        var four = new CpuReference(points).Compare(own.DeviceId, "example cpu", Cpu);
        Assert.Equal(4, four.Devices);
        Assert.Equal(80, four.GroupMedian);
        Assert.Null(four.Ratio);
        Assert.Empty(Assess(Standard, four).Details.Findings);
        var group = new CpuReference([.. points, Point(150)]);
        var five = group.Compare(own.DeviceId, "example cpu", Cpu);
        Assert.Equal(5, five.Devices);
        Assert.Equal(100, five.GroupMedian);
        Assert.Equal(100, five.Ratio);
        Assert.Contains("baterii", group.Compare(own.DeviceId, "example cpu", Cpu with { OnAc = false }).Reason);
        Assert.Null(group.Compare(null, "example cpu", Cpu).Ratio);
    }

    [Theory]
    [InlineData(69.99, "znacznie")]
    [InlineData(70, "Potencjalnie")]
    [InlineData(84.99, "Potencjalnie")]
    [InlineData(85, null)]
    public void RatioEdgesOnlyWarn(double score, string? message)
    {
        var group = new CpuReference(Enumerable.Range(1, 5).Select(_ => Point(100)));
        var comparison = group.Compare(Guid.NewGuid(), "example cpu", Cpu with { Score = score });
        Assert.Equal(score, comparison.Ratio!.Value, 8);
        var result = Assess(Standard, comparison);
        Assert.Equal(G.A, result.Grade);
        if (message == null) Assert.Empty(result.Details.Findings);
        else Assert.Contains(message, Assert.Single(result.Details.Findings).Description);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void NonpositiveMedianCannotProduceRatio(int score)
    {
        var group = new CpuReference(Enumerable.Range(1, 5).Select(_ => Point(score)));
        Assert.Null(group.Compare(Guid.NewGuid(), "example cpu", Cpu).Ratio);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CpuChecksumFromReportIncludesRejectedWarmup(bool warmup)
    {
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "report-1.0.json")))!;
        var cpu = data["benchmarks"]!["results"]![0]!;
        cpu["methodId"] = "CPU-ST";
        if (warmup)
        {
            cpu["trials"] = new JsonArray();
            cpu["reason"] = "ChecksumMismatch";
            cpu["status"] = "Failed";
        }
        else
            cpu["trials"] = JsonNode.Parse("""[{"value":100,"elapsed":"00:00:03","rejection":"ChecksumMismatch"}]""");
        var assessment = AssessmentMapping.Assess(null, null, data.ToJsonString(), new([]), DateTimeOffset.UtcNow);
        Assert.Equal(G.E, assessment.Grade);
        Assert.Equal("CPU-CHECKSUM", assessment.Details.Findings.First().RuleId);
    }

    [Fact]
    public void SuspectHealthAboveOneHundredIsWarningWithConsistentAbsoluteCapacities()
    {
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "report-1.0.json")))!;
        var battery = data["diagnostics"]!["battery"]!["batteries"]![0]!;
        battery["relative"]!["status"] = "Ok";
        battery["relative"]!["value"] = false;
        battery["full"]!["value"] = 103;
        battery["health"]!["value"] = 103;
        battery["health"]!["qualityReason"] = "OutOfRange";
        var result = AssessmentMapping.Assess(null, null, data.ToJsonString(), new([]), DateTimeOffset.UtcNow);
        Assert.Contains(result.Details.Findings, f => f.RuleId == "BATTERY-SUSPECT" && f.Impact == Impact.Warning);
        Assert.DoesNotContain(result.Details.Missing, m => m.Contains("Bateria"));
    }

    [Theory]
    [InlineData("ExternalUsb")]
    [InlineData("AgentDisk")]
    [InlineData("Undetermined")]
    public void AttachedDrivesAndMissingDesignCapacityAreNotFailures(string role)
    {
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "report-1.0.json")))!;
        data["inventory"]!["disks"]!["disks"]!["items"]![0]!["role"] = role;
        data["diagnostics"]!["diskHealth"]![0]!["disk"]!["role"] = role;
        data["diagnostics"]!["battery"]!["batteries"]![0]!["relative"]!["status"] = "Ok";
        data["diagnostics"]!["battery"]!["batteries"]![0]!["design"]!["value"] = 0;
        var assessment = AssessmentMapping.Assess(null, null, data.ToJsonString(), new([]), DateTimeOffset.UtcNow);
        Assert.Equal(G.Unverified, assessment.Grade);
        Assert.Empty(assessment.Details.Findings);
        Assert.Equal(3, assessment.Details.Missing.Count);
    }
}
