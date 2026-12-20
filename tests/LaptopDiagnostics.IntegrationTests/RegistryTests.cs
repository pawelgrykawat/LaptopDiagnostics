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
        using var filtered = await Post(client, "/", new() { ["number"] = "2", ["Status"] = "PendingReview" });
        var html = WebUtility.HtmlDecode(await filtered.Content.ReadAsStringAsync());
        Assert.Contains(last.Id.ToString(), html);
        Assert.Contains("⚠ Wymaga weryfikacji", html);
        Assert.DoesNotContain("Example", html);
        using var response = await Post(client, $"/Device/{last.Id}?handler=Confirm",
            new() { ["reason"] = "Test confirmation" });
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
        Assert.Contains("RAM-INTEGRITY", page);
        Assert.Contains("E · niesprawny", page);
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
        var list = await client.GetStringAsync("/");
        Assert.Contains("Example", list);
        Assert.DoesNotContain("SYNTHETIC-001", list);
        foreach (var query in new[] { " synthetic-001 ", "example", "MODEL" })
        {
            using var found = await Post(client, "/", new() { ["Query"] = query, ["Status"] = "Confirmed" });
            Assert.Contains(report.DeviceId.ToString()!, await found.Content.ReadAsStringAsync());
        }
        using var partial = await Post(client, "/", new() { ["Query"] = "SYNTHETIC" });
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
        var list = WebUtility.HtmlDecode(await client.GetStringAsync("/"));
        Assert.Contains("⚠ Nieprzypisany raport — Example Model", list);
        Assert.Contains($"/Report/{id}", list);
        Assert.Contains($"/Device/{device}", list);
        Assert.True(list.IndexOf($"/Report/{id}", StringComparison.Ordinal) < list.IndexOf($"/Device/{device}", StringComparison.Ordinal));
        using var filtered = await Post(client, "/", new() { ["Status"] = "PendingReview" });
        var onlyPending = await filtered.Content.ReadAsStringAsync();
        Assert.Contains($"/Report/{id}", onlyPending);
        Assert.DoesNotContain($"/Device/{device}", onlyPending);
        Assert.Contains("Brak wiarygodnych identyfikatorów", WebUtility.HtmlDecode(await client.GetStringAsync($"/Report/{id}")));
        string path = $"/Report/{id}";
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
        Assert.All(submissions, result => Assert.Equal("/", result.Headers.Location?.OriginalString));
        var report = await db.Reports.SingleAsync(r => r.ReportId == id);
        Assert.Equal(device, report.DeviceId);
        Assert.Equal(AssignmentStatus.Assigned, report.Status);
        Assert.Equal(PendingSample, report.OriginalBytes);
        var audit = await db.Audit.SingleAsync(a => a.Action == "AssignReport" && a.UserId == employee.Id && a.ObjectId == id);
        Assert.Contains("Test decision", audit.Result);
        Assert.Contains(device.ToString(), audit.Result);
        Assert.DoesNotContain(id.ToString(), await client.GetStringAsync("/"));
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
        using var comparison = await Post(client, $"/Report/{id}?handler=Compare", new() { ["candidate"] = original.ToString() });
        var masked = WebUtility.HtmlDecode(await comparison.Content.ReadAsStringAsync());
        Assert.Contains("Zgodne", masked);
        Assert.Contains("Różne", masked);
        Assert.DoesNotContain("SYNTHETIC-001", masked);
        using var result = await Post(client, $"/Report/{id}?handler=Decide",
            new() { ["decision"] = "new", ["reason"] = "Test" });
        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        Assert.Equal(2, await db.Devices.CountAsync());
        var device = (await db.Reports.SingleAsync(r => r.ReportId == id)).DeviceId;
        Assert.NotNull(device);
        Assert.Equal(IdentifierKind.SmbiosUuid, (await db.Identifiers.SingleAsync(i => i.DeviceId == device)).Kind);
        Assert.NotEqual(device, (await db.Identifiers.SingleAsync(i => i.Kind == IdentifierKind.SerialNumber)).DeviceId);
    }

    [PostgreSqlFact]
    public async Task ConflictIsRetainedWithoutAnInterfaceForEitherRole()
    {
        await Import(Sample);
        var bytes = Changed(root => root["agent"]!["version"] = "1.2.3");
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var host = WebTests.CreateHost();
        using var worker = WebTests.Client(host);
        await LoginEmployee(host, worker);
        Assert.DoesNotContain("Konflikty importu", await worker.GetStringAsync("/"));
        var html = await worker.GetStringAsync("/");
        string token = Regex.Match(html, """name="__RequestVerificationToken"[^>]+value="([^"]+)""").Groups[1].Value;
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token), "__RequestVerificationToken");
        form.Add(new ByteArrayContent(bytes), "ReportFile", "conflict.json");
        using var imported = await worker.PostAsync("/?handler=Import", form);
        Assert.Equal(HttpStatusCode.OK, imported.StatusCode);
        Assert.Contains("Ten raport już istnieje w systemie, a wgrywany plik różni się od oryginału — odrzucono. Jeśli laptop wymaga ponownego badania, uruchom agenta jeszcze raz.",
            WebUtility.HtmlDecode(await imported.Content.ReadAsStringAsync()));
        var conflict = await db.Conflicts.SingleAsync();
        Assert.Equal(bytes, conflict.OriginalBytes);
        Assert.Equal(Sample, (await db.Reports.SingleAsync()).OriginalBytes);
        Assert.True(await db.Audit.AnyAsync(a => a.Action == "Import" && a.Result == "Conflict" && a.ObjectId == conflict.ReportId));
        using var admin = WebTests.Client(host);
        var account = await Create(host, AccountRules.Admin);
        await Login(admin, account.UserName!);
        using var guest = WebTests.Client(host);
        foreach (var client in new[] { admin, worker, guest })
        {
            foreach (var path in new[] { "/Devices", "/Import", "/Review", $"/Review/{conflict.ReportId}", "/Conflicts" })
                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/Conflicts?handler=Download",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = conflict.Id.ToString() }))).StatusCode);
        }
        Assert.DoesNotContain("Konflikty importu", await admin.GetStringAsync("/"));
    }
}
