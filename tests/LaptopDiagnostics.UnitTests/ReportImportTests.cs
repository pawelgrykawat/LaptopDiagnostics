using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;

namespace LaptopDiagnostics.UnitTests;

public sealed class ReportImportTests
{
    private static readonly byte[] Sample = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "report-1.0.json"));

    private static byte[] Hash(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        return ReportCanonicalization.Hash(ReportCanonicalization.Read(document.RootElement));
    }

    [Fact]
    public void CanonicalHashIgnoresLayoutAndPropertyOrderButRetainsValues()
    {
        var root = JsonNode.Parse(Sample)!.AsObject();
        var reordered = new JsonObject(root.Reverse().Select(p =>
            new KeyValuePair<string, JsonNode?>(p.Key, p.Value?.DeepClone())));
        var hash = Hash(Sample);
        Assert.Equal(32, hash.Length);
        Assert.Equal(hash, Hash(JsonSerializer.SerializeToUtf8Bytes(reordered)));
        reordered["agent"]!["version"] = "0.4.1";
        Assert.NotEqual(hash, Hash(JsonSerializer.SerializeToUtf8Bytes(reordered)));
    }

    [Fact]
    public void StorageDictionaryKeysAreOrdered()
    {
        var root = JsonNode.Parse(Sample)!;
        var storage = root["diagnostics"]!["diskHealth"]![0]!["storage"]!["value"]!.AsObject();
        var counter = storage.First().Value!.DeepClone();
        storage.Add("Temperature", counter);
        var first = Hash(JsonSerializer.SerializeToUtf8Bytes(root));
        storage.Remove("Temperature");
        storage.Insert(0, "Temperature", counter);
        Assert.Equal(first, Hash(JsonSerializer.SerializeToUtf8Bytes(root)));
    }

    [Fact]
    public async Task MapsValidSyntheticReport()
    {
        var store = new RecordingStore();
        var result = await new ReportImport(store).ImportAsync(Sample, ImportChannel.Api);
        Assert.True(result.Status == ImportStatus.Imported, result.Reason);
        Assert.Equal(Sample, store.Saved!.OriginalBytes);
        Assert.Equal(ImportChannel.Api, store.Saved.Channel);
        Assert.Equal((decimal)ulong.MaxValue, store.Saved.Snapshot.RamBytes);
        Assert.True(Assert.Single(store.Saved.Benchmarks).OnAcPower);
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("version")]
    [InlineData("tooBig")]
    [InlineData("empty")]
    [InlineData("reportId")]
    [InlineData("emptyId")]
    [InlineData("agent")]
    [InlineData("inventory")]
    [InlineData("benchmarks")]
    [InlineData("diagnostics")]
    [InlineData("runContext")]
    [InlineData("nullSection")]
    [InlineData("missingNested")]
    [InlineData("nullReading")]
    public async Task InvalidInputNeverReachesStorage(string variant)
    {
        var root = JsonNode.Parse(Sample)!.AsObject();
        switch (variant)
        {
            case "version": root["schemaVersion"] = "9.0"; break;
            case "emptyId": root["reportId"] = Guid.Empty; break;
            case "nullSection": root["diagnostics"] = null; break;
            case "missingNested": root["inventory"]!.AsObject().Remove("memory"); break;
            case "nullReading": root["inventory"]!["device"]!["manufacturer"] = null; break;
            default: root.Remove(variant); break;
        }
        byte[] bytes = variant switch
        {
            "truncated" => Sample[..100],
            "tooBig" => new byte[ReportImport.MaxBytes + 1],
            "empty" => [],
            _ => Encoding.UTF8.GetBytes(root.ToJsonString())
        };
        var store = new RecordingStore();
        var result = await new ReportImport(store).ImportAsync(bytes, ImportChannel.File);
        Assert.Equal(ImportStatus.Rejected, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
        Assert.Null(store.Saved);
    }

    private sealed class RecordingStore : IReportStore
    {
        public DiagnosticReport? Saved { get; private set; }
        public Task<ImportResult> SaveAsync(DiagnosticReport report, IReadOnlyList<IdentifierKey> keys, CancellationToken token)
        {
            Saved = report;
            return Task.FromResult(new ImportResult(ImportStatus.Imported));
        }

        public Task<IReadOnlyList<RecentReport>> RecentAsync(CancellationToken token) => throw new NotSupportedException();
    }
}
