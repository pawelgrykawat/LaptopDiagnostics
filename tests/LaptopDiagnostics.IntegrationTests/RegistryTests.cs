using System.Net;
using System.Text.RegularExpressions;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static LaptopDiagnostics.IntegrationTests.AccountTests;

namespace LaptopDiagnostics.IntegrationTests;

public sealed partial class ReportImportTests
{
    private static byte[] PendingSample => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "pending-identification.json"));

    [PostgreSqlFact]
    public async Task PendingDevicesWithoutStudiesHaveStablePagesAndCanBeConfirmed()
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await Import(Sample);
        for (int i = 0; i <= DeviceRegistry.PageSize; i++)
            db.Devices.Add(new Device { Status = IdentificationStatus.PendingReview });
        await db.SaveChangesAsync();
        var registry = new DeviceRegistry(db);
        Task<List<DeviceRow>> Page(int number) => registry.SearchAsync(null, IdentificationStatus.PendingReview,
            null, null, false, number, default);
        var first = await Page(1);
        var last = Assert.Single(await Page(2));
        Assert.Equal(DeviceRegistry.PageSize + 1, first.Count);
        Assert.Equal(last.Id, first[^1].Id);
        Assert.Null(last.Last);
        Assert.Equal(0, last.Count);
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        var employee = await LoginEmployee(host, client);
        Assert.Contains(last.Id.ToString(), await client.GetStringAsync("/Review?number=2"));
        using var response = await Post(client, "/Review?handler=Confirm",
            new() { ["device"] = last.Id.ToString(), ["reason"] = "Test confirmation" });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Empty(await Page(2));
        Assert.True(await db.Audit.AnyAsync(a => a.UserId == employee.Id && a.ObjectId == last.Id && a.Action == "ConfirmDevice"));
    }

    [PostgreSqlFact]
    public async Task RamIntegrityReportShowsPatternsInsteadOfAnInventedMedian()
    {
        var bytes = Changed(root =>
        {
            var benchmark = root["benchmarks"]!["results"]![0]!;
            benchmark["methodId"] = "RAM-INT";
            benchmark["median"] = null;
            benchmark["context"]!["power"]!["effectiveOverlayScheme"] = Guid.Empty.ToString();
            benchmark["checks"] = System.Text.Json.Nodes.JsonNode.Parse("""
                [{"pattern":"Alternating","checkedBytes":"1024","mismatches":"2","firstByteOffsets":["0","1"],"elapsed":"00:00:01"}]
                """);
        });
        Assert.Equal(MatchKind.New, (await Import(bytes)).Match);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = await db.Reports.Select(r => r.ReportId).SingleAsync();
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        await LoginEmployee(host, client);
        string page = WebUtility.HtmlDecode(await client.GetStringAsync($"/Report/{id}"));
        Assert.Contains("AA/55", page);
        Assert.Contains("niezgodności 2", page);
        Assert.Contains("Zasilacz · Zrównoważony", page);
        Assert.DoesNotContain("1000 MB/s", page);
    }

    [PostgreSqlFact]
    public async Task EmployeeSearchIsExactAndDownloadRetainsBytes()
    {
        await Import(Sample);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var report = await db.Reports.SingleAsync();
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        var employee = await LoginEmployee(host, client);
        var list = await client.GetStringAsync("/Devices");
        Assert.Contains("Example", list);
        Assert.DoesNotContain("SYNTHETIC-001", list);
        foreach (var query in new[] { " synthetic-001 ", "example", "MODEL" })
        {
            using var found = await Post(client, "/Devices", new() { ["Query"] = query, ["Status"] = "Confirmed" });
            Assert.Contains(report.DeviceId.ToString()!, await found.Content.ReadAsStringAsync());
        }
        using var partial = await Post(client, "/Devices", new() { ["Query"] = "SYNTHETIC" });
        Assert.DoesNotContain(report.DeviceId.ToString()!, await partial.Content.ReadAsStringAsync());
        var path = $"/Report/{report.ReportId}";
        var page = WebUtility.HtmlDecode(await client.GetStringAsync(path));
        foreach (var text in new[] { "DISK-SR", "NVMe SMART", "⚠ wymaga weryfikacji", "Wymaga uprawnień administratora", "Brak danych" })
            Assert.Contains(text, page);
        using var file = await Post(client, path + "?handler=Download", new());
        Assert.Equal("attachment", file.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(Sample, await file.Content.ReadAsByteArrayAsync());
        Assert.True(await db.Audit.AnyAsync(a => a.Action == "DownloadReport" && a.UserId == employee.Id && a.ObjectId == report.ReportId));
    }

    [PostgreSqlFact]
    public async Task ReviewComparisonAndConcurrentAssignmentRecordOneDecision()
    {
        await Import(Sample);
        Assert.Equal(MatchKind.PendingReview, (await Import(PendingSample)).Match);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = await db.Reports.Where(r => r.DeviceId == null).Select(r => r.ReportId).SingleAsync();
        var device = await db.Devices.Select(d => d.Id).SingleAsync();
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        var employee = await LoginEmployee(host, client);
        Assert.Contains("Brak wiarygodnych identyfikatorów", WebUtility.HtmlDecode(await client.GetStringAsync("/Review")));
        string path = $"/Review/{id}";
        using var found = await Post(client, path + "?handler=Search", new() { ["Query"] = "synthetic-001" });
        Assert.Contains(device.ToString(), await found.Content.ReadAsStringAsync());
        using var compare = await Post(client, path + "?handler=Compare", new() { ["candidate"] = device.ToString(), ["show"] = "true" });
        string html = await compare.Content.ReadAsStringAsync();
        Assert.Contains("SYNTHETIC-001", html);
        Assert.Contains("Brak wiarygodnej pary", html);
        string token = Regex.Match(html, """name="__RequestVerificationToken"[^>]+value="([^"]+)""").Groups[1].Value;
        Task<HttpResponseMessage> Assign(string reason) => client.PostAsync(path + "?handler=Decide",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["candidate"] = device.ToString(), ["decision"] = "assign", ["reason"] = reason,
                ["__RequestVerificationToken"] = token
            }));
        Assert.Equal(HttpStatusCode.OK, (await Assign(" ")).StatusCode);
        var submissions = await Task.WhenAll(Assign("Test decision"), Assign("Test decision"));
        Assert.All(submissions, result => Assert.Equal(HttpStatusCode.Redirect, result.StatusCode));
        Assert.All(submissions, result => Assert.Equal("/Review", result.Headers.Location?.OriginalString));
        var report = await db.Reports.SingleAsync(r => r.ReportId == id);
        Assert.Equal(device, report.DeviceId);
        Assert.Equal(AssignmentStatus.Assigned, report.Status);
        Assert.Equal(PendingSample, report.OriginalBytes);
        var audit = await db.Audit.SingleAsync(a => a.Action == "AssignReport" && a.UserId == employee.Id && a.ObjectId == id);
        Assert.Contains("Test decision", audit.Result);
        Assert.Contains(device.ToString(), audit.Result);
        Assert.DoesNotContain(id.ToString(), await client.GetStringAsync("/Review"));
    }

    [PostgreSqlFact]
    public async Task NewDeviceDecisionLeavesConflictingKeyWithItsOwner()
    {
        await Import(Sample);
        var id = Guid.NewGuid();
        var bytes = Changed(root =>
        {
            root["reportId"] = id;
            root["inventory"]!["identifiers"]!["smbiosUuid"]!["value"] = Guid.NewGuid().ToString();
        });
        Assert.Equal(MatchKind.PendingReview, (await Import(bytes)).Match);
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        await LoginEmployee(host, client);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var original = await db.Devices.Select(d => d.Id).SingleAsync();
        using var comparison = await Post(client, $"/Review/{id}?handler=Compare", new() { ["candidate"] = original.ToString() });
        var masked = WebUtility.HtmlDecode(await comparison.Content.ReadAsStringAsync());
        Assert.Contains("Zgodne", masked);
        Assert.Contains("Różne", masked);
        Assert.DoesNotContain("SYNTHETIC-001", masked);
        using var result = await Post(client, $"/Review/{id}?handler=Decide",
            new() { ["decision"] = "new", ["reason"] = "Test" });
        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        Assert.Equal(2, await db.Devices.CountAsync());
        var device = (await db.Reports.SingleAsync(r => r.ReportId == id)).DeviceId;
        Assert.NotNull(device);
        Assert.Equal(IdentifierKind.SmbiosUuid, (await db.Identifiers.SingleAsync(i => i.DeviceId == device)).Kind);
        Assert.NotEqual(device, (await db.Identifiers.SingleAsync(i => i.Kind == IdentifierKind.SerialNumber)).DeviceId);
    }

    [PostgreSqlFact]
    public async Task ConflictFilesAreAdminOnly()
    {
        await Import(Sample);
        var bytes = Changed(root => root["agent"]!["version"] = "1.2.3");
        await Import(bytes);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var conflict = await db.Conflicts.SingleAsync();
        await using var host = WebTests.CreateHost();
        using var worker = WebTests.Client(host);
        await LoginEmployee(host, worker);
        Assert.DoesNotContain("Konflikty importu", await worker.GetStringAsync("/"));
        Assert.Equal(HttpStatusCode.Forbidden, (await worker.GetAsync("/Conflicts")).StatusCode);
        const string url = "/Conflicts?handler=Download";
        Assert.Equal(HttpStatusCode.Forbidden, (await worker.PostAsync(url, new FormUrlEncodedContent(
            new Dictionary<string, string> { ["id"] = conflict.Id.ToString() }))).StatusCode);
        using var admin = WebTests.Client(host);
        var account = await Create(host, AccountRules.Admin);
        await Login(admin, account.UserName!);
        using var file = await Post(admin, url, new() { ["id"] = conflict.Id.ToString() });
        Assert.Equal(bytes, await file.Content.ReadAsByteArrayAsync());
        Assert.True(await db.Audit.AnyAsync(a => a.Action == "DownloadConflict" && a.UserId == account.Id && a.ObjectId == conflict.Id));
    }
}
