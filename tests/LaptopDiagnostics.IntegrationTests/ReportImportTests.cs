using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace LaptopDiagnostics.IntegrationTests;

public sealed partial class ReportImportTests : IAsyncLifetime
{
    private static readonly byte[] Sample = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "report-1.0.json"));
    private readonly ServiceProvider services = Services();

    private static ServiceProvider Services(SaveChangesInterceptor? interceptor = null)
    {
        var collection = new ServiceCollection()
            .AddInfrastructure(DatabaseTarget.IntegrationTest, TestDatabaseSettings.ReadConnectionString());
        if (interceptor != null)
            collection.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(interceptor));
        return collection.BuildServiceProvider();
    }

    private async Task CleanAsync()
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actual = await db.Database.SqlQueryRaw<string>("SELECT current_database() AS \"Value\"").SingleAsync();
        if (!DatabaseTarget.IntegrationTest.Accepts(actual))
            throw new InvalidOperationException("Wymagana baza laptopdiagnostics_test.");
        await db.Database.ExecuteSqlRawAsync("""
            TRUNCATE laptopdiagnostics.visual_assessments, laptopdiagnostics.valuation_decisions, laptopdiagnostics.valuations,
                laptopdiagnostics.technical_assessments, laptopdiagnostics.report_import_conflicts, laptopdiagnostics.benchmark_results,
                laptopdiagnostics.hardware_snapshots, laptopdiagnostics.diagnostic_reports,
                laptopdiagnostics.device_identifiers, laptopdiagnostics.devices
            """);
    }

    public Task InitializeAsync() => CleanAsync();

    public async Task DisposeAsync()
    {
        try { await CleanAsync(); }
        finally { await services.DisposeAsync(); }
    }

    private async Task<ImportResult> Import(byte[] bytes, ImportChannel channel = ImportChannel.File,
        ServiceProvider? provider = null)
    {
        await using var scope = (provider ?? services).CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ReportImport>().ImportAsync(bytes, channel);
    }

    private static byte[] Changed(Action<JsonNode> edit)
    {
        var node = JsonNode.Parse(Sample)!;
        edit(node);
        return JsonSerializer.SerializeToUtf8Bytes(node);
    }

    [PostgreSqlFact]
    public async Task PersistsOriginalAndProjectionOnceAcrossChannels()
    {
        var result = await Import(Sample);
        Assert.Equal(new ImportResult(ImportStatus.Imported, MatchKind.New), result);
        var duplicate = await Import(Changed(_ => { }), ImportChannel.Api);
        Assert.Equal(ImportStatus.AlreadyImported, duplicate.Status);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var report = await db.Reports.Include(r => r.Snapshot).Include(r => r.Benchmarks).SingleAsync();
        Assert.Equal(Sample, report.OriginalBytes);
        Assert.Equal(ImportChannel.File, report.Channel);
        Assert.Equal("Example", report.Snapshot.Manufacturer);
        Assert.Equal((decimal)ulong.MaxValue, report.Snapshot.RamBytes);
        Assert.Equal("DISK-SR", Assert.Single(report.Benchmarks).MethodId);
        Assert.Equal(2, await db.Identifiers.CountAsync());
        Assert.Equal(1, await db.Devices.CountAsync());
        Assert.Empty(await db.Conflicts.ToListAsync());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Sample), JsonNode.Parse(report.ContentJson)));
    }

    [PostgreSqlFact]
    public async Task ConflictRetainsOriginalAndCapturesOtherBytes()
    {
        Assert.Equal(ImportStatus.Imported, (await Import(Sample)).Status);
        var changed = Changed(root => root["agent"]!["version"] = "0.5.0");
        Assert.Equal(ImportStatus.Conflict, (await Import(changed, ImportChannel.Api)).Status);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var original = await db.Reports.SingleAsync();
        var conflict = await db.Conflicts.SingleAsync();
        Assert.Equal(Sample, original.OriginalBytes);
        Assert.Equal(changed, conflict.OriginalBytes);
        Assert.Equal(ImportChannel.Api, conflict.Channel);
        Assert.NotEqual(original.ContentHash, conflict.ReceivedHash);
        Assert.Equal(1, await db.Snapshots.CountAsync());
    }

    [PostgreSqlFact]
    public async Task FiveConcurrentImportsCommitOnce()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Import(Sample)));
        Assert.Single(results, r => r.Status == ImportStatus.Imported);
        Assert.Equal(4, results.Count(r => r.Status == ImportStatus.AlreadyImported));
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.Reports.CountAsync());
        Assert.Equal(1, await db.Devices.CountAsync());
        Assert.Equal(2, await db.Identifiers.CountAsync());
        Assert.False(await db.Conflicts.AnyAsync());
    }

    [PostgreSqlFact]
    public async Task FailureAfterFirstWriteRollsBackDeviceAndIdentifiers()
    {
        var failure = new AfterWriteFailure();
        await using var broken = Services(failure);
        Assert.Equal(ImportStatus.Rejected, (await Import(Sample, provider: broken)).Status);
        Assert.True(failure.Written);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Devices.AnyAsync());
        Assert.False(await db.Identifiers.AnyAsync());
        Assert.False(await db.Reports.AnyAsync());
        Assert.False(await db.Snapshots.AnyAsync());
        Assert.False(await db.Benchmarks.AnyAsync());
    }

    private sealed class AfterWriteFailure : SaveChangesInterceptor
    {
        public bool Written { get; private set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            Written = result > 0;
            throw new InvalidOperationException("Synthetic failure after SQL write");
        }
    }

    [PostgreSqlFact]
    public async Task UsbAndAgentMediaDoNotSplitConfigurationHistoryAndMigrationPreservesReports()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        static JsonArray Disks(JsonNode root) => root["inventory"]!["disks"]!["disks"]!["items"]!.AsArray();
        var first = Changed(root =>
        {
            root["reportId"] = firstId;
            root["createdAtUtc"] = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        });
        var second = Changed(root =>
        {
            root["reportId"] = secondId;
            root["createdAtUtc"] = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
            foreach (var role in new[] { "ExternalUsb", "AgentDisk", "Undetermined" })
            {
                var disk = Disks(root)[0]!.DeepClone();
                disk["role"] = role;
                disk["model"]!["value"] = "Flash " + role;
                Disks(root).Add(disk);
            }
        });
        Assert.Equal(MatchKind.New, (await Import(first)).Match);
        Assert.Equal(MatchKind.Existing, (await Import(second)).Match);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        async Task<DiagnosticReport> Read(Guid id) =>
            await db.Reports.AsNoTracking().Include(r => r.Snapshot).SingleAsync(r => r.ReportId == id);
        var old = await Read(firstId);
        var current = await Read(secondId);
        Assert.Single(JsonNode.Parse(current.Snapshot.DisksJson)!.AsArray());
        Assert.Empty(DeviceHistory.Changes(old.Snapshot, current.Snapshot));

        // Recreate the legacy projection using the real migration rollback, then test its upgrade.
        Assert.True(DatabaseTarget.IntegrationTest.Accepts(db.Database.GetDbConnection().Database));
        // Run only the data migration, preserving all later tables and their contents.
        var migration = new LaptopDiagnostics.Infrastructure.Migrations.InternalDiskSnapshots();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var down = Assert.IsType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>(Assert.Single(migration.DownOperations));
            var up = Assert.IsType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>(Assert.Single(migration.UpOperations));
            // Execute the migration verbatim: the JSON path contains literal braces.
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.Transaction = tx.GetDbTransaction();
            command.CommandText = down.Sql;
            await command.ExecuteNonQueryAsync();
            Assert.Equal(4, JsonNode.Parse((await Read(secondId)).Snapshot.DisksJson)!.AsArray().Count);
            command.CommandText = up.Sql;
            await command.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        }
        var migrated = await Read(secondId);
        Assert.Single(JsonNode.Parse(migrated.Snapshot.DisksJson)!.AsArray());
        Assert.Equal(second, migrated.OriginalBytes);
        Assert.Equal(first, (await Read(firstId)).OriginalBytes);
        Assert.Equal(current.ContentHash, migrated.ContentHash);
        Assert.Equal(current.ContentJson, migrated.ContentJson);

        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        await AccountTests.LoginEmployee(host, client);
        var html = WebUtility.HtmlDecode(await client.GetStringAsync($"/Device/{old.DeviceId}"));
        Assert.Single(Regex.Matches(html, "Konfiguracja od "));
        Assert.Contains($"/Report/{firstId}", html);
        Assert.Contains($"/Report/{secondId}", html);
        Assert.DoesNotContain("Flash", html);
        var details = WebUtility.HtmlDecode(await client.GetStringAsync($"/Report/{secondId}"));
        Assert.Contains("Podłączone nośniki", details);
        Assert.Contains("Flash ExternalUsb", details);
        Assert.Contains("Flash AgentDisk", details);
        Assert.Contains("Flash Undetermined", details);
    }

    [PostgreSqlFact]
    public async Task RamUpgradeKeepsBothSnapshotsForOneDevice()
    {
        static byte[] Memory(int gib, int day) => Changed(root =>
        {
            root["reportId"] = Guid.CreateVersion7();
            root["createdAtUtc"] = new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero);
            var memory = root["inventory"]!["memory"]!;
            var size = ((long)gib << 30).ToString();
            memory["moduleTotal"]!["value"]!["bytes"] = size;
            memory["modules"]!["items"]![0]!["capacity"]!["value"]!["bytes"] = size;
        });
        Assert.Equal(MatchKind.New, (await Import(Memory(8, 1))).Match);
        Assert.Equal(MatchKind.Existing, (await Import(Memory(16, 2))).Match);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.Devices.CountAsync());
        Assert.Equal(1, await db.Reports.Select(r => r.DeviceId).Distinct().CountAsync());
        Assert.Equal(new decimal?[] { 8L << 30, 16L << 30 },
            await db.Snapshots.OrderBy(s => s.RamBytes).Select(s => s.RamBytes).ToArrayAsync());
        Assert.All(await db.Identifiers.ToListAsync(), id =>
            Assert.Equal(TimeSpan.FromDays(1), id.LastSeenUtc - id.FirstSeenUtc));
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        await AccountTests.LoginEmployee(host, client);
        var deviceId = await db.Devices.Select(d => d.Id).SingleAsync();
        var html = WebUtility.HtmlDecode(await client.GetStringAsync($"/Device/{deviceId}"));
        Assert.Contains("8 GiB → 16 GiB", html);
        Assert.Equal(2, Regex.Matches(html, "Konfiguracja od ").Count);
        Assert.Contains("Badania (2)", html);
        Assert.DoesNotContain("SYNTHETIC-001", html);
        var shown = await AccountTests.Post(client, $"/Device/{deviceId}?handler=Show", new());
        Assert.Contains("SYNTHETIC-001", await shown.Content.ReadAsStringAsync());
        var filtered = await AccountTests.Post(client, "/", new() { ["FromDate"] = "2026-01-03" });
        Assert.DoesNotContain(deviceId.ToString(), await filtered.Content.ReadAsStringAsync());
    }

    [PostgreSqlFact]
    public async Task MissingReliableIdentifiersStoreUnassignedReport()
    {
        var bytes = Changed(root =>
        {
            root["inventory"]!["identifiers"]!["serialNumber"]!["value"] = "System Serial Number";
            root["inventory"]!["identifiers"]!["smbiosUuid"]!["value"] = Guid.Empty.ToString();
        });
        var result = await Import(bytes);
        Assert.Equal(new ImportResult(ImportStatus.Imported, MatchKind.PendingReview), result);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var pending = await db.Reports.SingleAsync();
        Assert.Null(pending.DeviceId);
        Assert.Equal(AssignmentStatus.PendingIdentification, pending.Status);
        Assert.False(await db.Devices.AnyAsync());
        Assert.False(await db.Identifiers.AnyAsync());
        Assert.Equal(1, await db.Snapshots.CountAsync());
    }

    [PostgreSqlFact]
    public async Task ContradictoryIdentifiersLeaveReportPending()
    {
        Assert.Equal(MatchKind.New, (await Import(Sample)).Match);
        var second = Changed(root =>
        {
            root["reportId"] = Guid.CreateVersion7();
            root["inventory"]!["identifiers"]!["serialNumber"]!["value"] = "SYNTHETIC-002";
            root["inventory"]!["identifiers"]!["smbiosUuid"]!["value"] = Guid.NewGuid().ToString();
        });
        Assert.Equal(MatchKind.New, (await Import(second)).Match);
        var ambiguous = Changed(root =>
        {
            root["reportId"] = Guid.CreateVersion7();
            root["inventory"]!["identifiers"]!["serialNumber"]!["value"] = "SYNTHETIC-002";
        });
        Assert.Equal(MatchKind.PendingReview, (await Import(ambiguous)).Match);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var pending = await db.Reports.SingleAsync(r => r.Status == AssignmentStatus.PendingIdentification);
        Assert.Null(pending.DeviceId);
        Assert.Equal(2, await db.Devices.CountAsync());
        Assert.Equal(4, await db.Identifiers.CountAsync());
    }

    [PostgreSqlFact]
    public async Task InlineImportRejectsOversizeWithoutAddingAStudy()
    {
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        await AccountTests.LoginEmployee(host, client);
        var html = await client.GetStringAsync("/");
        Assert.Contains("/?handler=Import", html);
        var token = Regex.Match(html, """name="__RequestVerificationToken"[^>]+value="([^"]+)""");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token.Groups[1].Value), "__RequestVerificationToken");
        form.Add(new ByteArrayContent(new byte[ReportImport.MaxBytes + 1]), "ReportFile", "large.json");
        using var response = await client.PostAsync("/?handler=Import", form);
        Assert.Contains("Plik przekracza limit 5 MiB.", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        using var scope = services.CreateScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Reports.AnyAsync());
    }

    [PostgreSqlFact]
    public async Task RazorFormRequiresAntiforgeryTokenAndShowsImportedReport()
    {
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        var employee = await AccountTests.LoginEmployee(host, client);
        using var missing = await client.PostAsync("/?handler=Import", new MultipartFormDataContent());
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var page = await client.GetStringAsync("/");
        var token = Regex.Match(page, """name="__RequestVerificationToken"[^>]+value="([^"]+)""");
        Assert.True(token.Success);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token.Groups[1].Value), "__RequestVerificationToken");
        form.Add(new ByteArrayContent(Sample), "ReportFile", "sample.json");
        using var response = await client.PostAsync("/?handler=Import", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("Zaimportowano raport.", body);
        Assert.Contains("Nowe urządzenie.", body);
        Assert.Contains("Example", body);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var report = await db.Reports.SingleAsync();
        Assert.Equal(employee.Id, report.ImportedByUserId);
        var details = WebUtility.HtmlDecode(await client.GetStringAsync($"/Device/{report.DeviceId}"));
        Assert.Contains("Zaimportował", details);
        Assert.Contains(employee.DisplayName, details);
        Assert.True(await db.Audit.AnyAsync(a => a.UserId == employee.Id && a.Action == "Import"
            && a.ObjectId == report.ReportId && a.Result == "Imported"));
    }
}
