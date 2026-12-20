using System.Text.Json;
using System.Text.Json.Schema;
using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Tests;

public sealed partial class ReportTests
{
    private static readonly System.Text.Json.Serialization.Metadata.JsonTypeInfo<DiagnosticReport> Type =
        ReportJsonContext.Default.DiagnosticReport;

    private static DiagnosticReport Example()
    {
        static HardwareReading<string> Text(string value) => HardwareReading<string>.Ok("Synthetic", value, value);
        static HardwareReading<int> Number(int value) => HardwareReading<int>.Ok("Synthetic", value);
        var capacity = HardwareReading<MemoryCapacity>.Ok("Synthetic", new(ulong.MaxValue));
        var temp = HardwareReading<double>.Ok("Test", 27.8, "3010", QualityReason.ConstantOverSamples);
        var status = HardwareReading<bool>.AccessDenied("Synthetic");
        var disk = new PhysicalDisk(Text("0"), Text("Example"), Text("SSD"), Number(4), Number(17),
            capacity, Number(0), DiskRole.Internal);
        var inventory = new DeviceInventory(new(Text("Example"), Text("Model"), Text("Family")),
            new(Text("SYNTHETIC-001"), Text("12345678-1234-4321-8123-123456789ABC")),
            new(Text("Windows"), Text("10.0"), Text("12345"), HardwareReading<string>.Failed("OS", "Synthetic error")),
            new([new(Text("CPU"), Text("Maker"), Number(4), Number(8), Number(3000))], null),
            new(new([new(capacity, Text("DIMM"), Text("A"), Number(3200), Number(3200),
                Text("Maker"), Text("Part"), Number(26))], null), capacity, null, capacity),
            new([new(Text("GPU"), Text("Maker"), Text("1"), Text(@"PCI\TEST"), Text("GPU"),
                GraphicsAdapterKind.Physical)], null), new(new([disk], null), AgentDiskStatus.Undetermined));
        var log = new NvmeLog(CriticalWarning.SpareLow | CriticalWarning.Temperature, temp, 9, 10, 2,
            new(UInt128.MaxValue), new(123), UInt128.MaxValue, 2, 1, 0, 0);
        var battery = new Battery(Text("Example"), Text("Battery"), Text("Li"), Number(100), Number(90),
            Number(60), status, HardwareReading<double>.Ok("Derived", 90),
            HardwareReading<int>.NotAvailable("Battery", "0", NotAvailableReason.CyclesNotReported),
            Number(12000), status, status, status);
        var diagnostics = new Diagnostics(new([battery], [Number(70)], [status]),
            [new(disk, HardwareReading<NvmeLog>.Ok("NVMe", log),
                HardwareReading<IReadOnlyDictionary<string, HardwareReading<ulong>>>.Ok("Storage",
                    new Dictionary<string, HardwareReading<ulong>> { ["Wear"] = HardwareReading<ulong>.Ok("Wear", 2) }))],
            [new("ACPI", [temp])]);
        var now = DateTimeOffset.UnixEpoch;
        var agent = new AgentInfo("0.4.0", "10.0.0", "X64");
        var context = new BenchmarkContext(now, agent.Version, 1, null, new(1), [temp], [])
            { Disk = new("C:", 1 << 30, 1 << 20, Cleanup: DiskCleanup.Removed) };
        return new(DiagnosticReport.CurrentSchema, Guid.Parse("00000000-0000-7000-8000-000000000001"),
            now, agent, new(false, AgentMedium.Unknown), inventory, diagnostics, new(BenchmarkRunStatus.Recorded,
            [new("DISK-SR", "1.1", "MB/s", context, BenchmarkStatus.Completed, null,
                [new(1000, TimeSpan.FromSeconds(1))], 1000, 1000, 1000)]));
    }

    [Fact]
    public void FullRoundTripPreservesNumbersAndTextEnums()
    {
        string json = JsonSerializer.Serialize(Example(), Type);
        Assert.Contains("\"status\": \"AccessDenied\"", json);
        Assert.Contains($"\"hours\": \"{UInt128.MaxValue}\"", json);
        var copy = JsonSerializer.Deserialize(json, Type)!;
        Assert.Equal(UInt128.MaxValue, copy.Diagnostics.DiskHealth[0].Smart!.Value!.Read.Count);
        Assert.Equal(ulong.MaxValue, copy.Inventory.Memory.ModuleTotal.Value!.Bytes);
        Assert.Equal(json, JsonSerializer.Serialize(copy, Type));
    }

    [Fact]
    public void GoldenFile() => CheckFixture("Fixtures/report-1.0.json", JsonSerializer.Serialize(Example(), Type));

    [Fact]
    public void Schema()
    {
        var schema = Type.GetJsonSchemaAsNode(new()
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) =>
            {
                var type = context.TypeInfo.Type;
                var number = Nullable.GetUnderlyingType(type) ?? type;
                if (number != typeof(UInt128) && number != typeof(ulong) && number != typeof(long)) return node;
                return new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = number == type ? "string" : new System.Text.Json.Nodes.JsonArray("string", "null"),
                    ["pattern"] = number == typeof(long) ? "^-?(0|[1-9][0-9]*)$" : "^(0|[1-9][0-9]*)$"
                };
            }
        });
        schema["properties"]!["schemaVersion"]!["const"] = DiagnosticReport.CurrentSchema;
        CheckFixture("../../src/LaptopDiagnostics.Contracts/Schema/diagnostic-report-1.0.schema.json",
            schema.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void CheckFixture(string relative, string actual,
        [System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        string path = Path.Combine(Path.GetDirectoryName(source)!, relative);
        if (Environment.GetEnvironmentVariable("LD_GENERATE_FIXTURES") == "1")
            File.WriteAllText(path, actual + Environment.NewLine);
        Assert.Equal(File.ReadAllText(path).TrimEnd().ReplaceLineEndings("\n"), actual.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ScrubsLocalNetworkAndAccountDetailsWithoutChangingIdentifiers()
    {
        var privacy = new ReportPrivacy(@"C:\Users\TestAccount", @"C:\Users\TestAccount\Local\Temp\",
            "TestAccount", "TestHost");
        var data = Example();
        var error = HardwareReading<string>.Failed("OS",
            @"'C:\Users\TestAccount\Local\Temp\a' 'c:\users\testaccount\b' '\\TestHost\share\file' 'D:\TestFolder\a' TestAccount TestHost");
        var clean = privacy.Protect(data with { Inventory = data.Inventory with
            { Windows = data.Inventory.Windows with { Version = error } } });
        string json = JsonSerializer.Serialize(clean, Type);
        Assert.Contains("%TEMP%", json);
        Assert.Contains("%USERPROFILE%", json);
        foreach (string forbidden in new[] { "TestAccount", "TestHost", "share", "TestFolder", "Users" })
            Assert.DoesNotContain(forbidden, json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SYNTHETIC-001", json);
        Assert.Contains(data.Inventory.Identifiers.SmbiosUuid.Value!, json);
    }

    [Fact]
    public void NameHasSafeShortLabelAndUtcTime()
    {
        var data = Example();
        var device = data.Inventory.Device with { Manufacturer = HardwareReading<string>.Ok("Test",
            "A*?:/\\<>|\"" + new string('B', 70)) };
        var name = ReportSession.FileName(data with { Inventory = data.Inventory with { Device = device } });
        Assert.Equal($"LD_19700101-000000_A-{new string('B', 38)}_00000000.json", name);
    }

    [Theory]
    [InlineData(7, false, AgentMedium.Usb)]
    [InlineData(17, false, AgentMedium.Internal)]
    [InlineData(0, false, AgentMedium.Unknown)]
    [InlineData(17, true, AgentMedium.Network)]
    public void ClassifiesAgent(int bus, bool network, AgentMedium medium)
    {
        var disk = Example().Diagnostics.DiskHealth[0].Disk with
            { Role = DiskRole.AgentDisk, BusType = HardwareReading<int>.Ok("Bus", bus) };
        Assert.Equal(medium, ReportSession.Medium(new(new([disk], null), AgentDiskStatus.Identified), network));
    }

    private static ReportSession Session()
    {
        var data = Example();
        var session = new ReportSession(data.Agent, false, false);
        session.SetDevice(data.Inventory, data.Diagnostics);
        return session;
    }

    [Fact]
    public void SavesOnceWithoutBenchmarksThenCreatesNewSnapshot()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var session = Session();
            string path = session.Save(dir.FullName);
            Assert.Equal(path, session.Save(dir.FullName));
            Assert.Single(dir.GetFiles());
            var report = JsonSerializer.Deserialize(File.ReadAllBytes(path), Type)!;
            Assert.Equal(7, report.ReportId.Version);
            Assert.Equal(BenchmarkRunStatus.NotRun, report.Benchmarks.Status);
            Assert.Empty(report.Benchmarks.Results);
            session.SetBenchmarks(Example().Benchmarks);
            var second = session.Save(Path.Combine(dir.FullName, "again"));
            var updated = JsonSerializer.Deserialize(File.ReadAllBytes(second), Type)!;
            Assert.NotEqual(report.ReportId, updated.ReportId);
            Assert.Single(updated.Benchmarks.Results);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void RefusesToOverwriteExistingFileOrConfirmTamperedReport()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var session = Session();
            var path = session.Save(dir.FullName);
            File.WriteAllText(path, "existing");
            Assert.Throws<IOException>(() => new ReportFiles().Write(path, [1, 2, 3]));
            Assert.Throws<InvalidDataException>(() => session.Save(dir.FullName));
            Assert.Equal("existing", File.ReadAllText(path));
            Assert.Single(dir.GetFiles());
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("write")]
    [InlineData("move")]
    [InlineData("verify")]
    public void FailedSaveLeavesNoReportOrTemp(string stage)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var session = Session();
            var files = new BrokenFiles(stage);
            Assert.ThrowsAny<Exception>(() => session.Save(dir.FullName, files));
            Assert.Null(session.SavedPath);
            Assert.Empty(dir.GetFiles());
            Assert.Equal(files.Original, File.ReadAllBytes(session.Save(dir.FullName)));
        }
        finally { dir.Delete(true); }
    }

    private sealed class BrokenFiles(string stage) : ReportFiles
    {
        public byte[]? Original { get; private set; }
        protected override void Store(FileStream stream, ReadOnlySpan<byte> bytes)
        {
            Original = bytes.ToArray();
            if (stage == "write")
            {
                stream.Write(bytes[..10]);
                throw new IOException("Full");
            }
            base.Store(stream, bytes);
        }

        protected override void Move(string temp, string path)
        {
            if (stage == "move") throw new UnauthorizedAccessException();
            base.Move(temp, path);
        }

        protected override byte[] Read(string path, int size) =>
            stage == "verify" ? "null"u8.ToArray() : base.Read(path, size);
    }
}
