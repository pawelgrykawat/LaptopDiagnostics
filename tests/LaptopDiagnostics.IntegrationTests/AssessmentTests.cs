using System.Net;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LaptopDiagnostics.IntegrationTests;

public sealed partial class ReportImportTests
{
    [PostgreSqlFact]
    public async Task BothChannelsAssessOnceAndPanelShowsLatestStudyAndHistory()
    {
        Assert.Equal(ImportStatus.Imported, (await Import(Sample, ImportChannel.Api)).Status);
        Assert.Equal(ImportStatus.AlreadyImported, (await Import(Sample)).Status);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var first = await db.Assessments.AsNoTracking().SingleAsync();
        Assert.Equal(TechnicalGrade.D, first.Grade);
        Assert.Equal("1.1", first.RuleVersion);
        Assert.Equal("DISK-NVME-SPARE", first.Details.Findings.First().RuleId);
        var secondId = Guid.CreateVersion7();
        var newer = Changed(root =>
        {
            root["reportId"] = secondId;
            root["createdAtUtc"] = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
            root["diagnostics"]!["diskHealth"]![0]!["smart"]!["value"]!["warning"] = "ReadOnly";
        });
        Assert.Equal(ImportStatus.Imported, (await Import(newer)).Status);
        var service = scope.ServiceProvider.GetRequiredService<AssessmentService>();
        Assert.Equal(0, await service.RecalculateAsync(true, default));
        Assert.Equal(2, await service.RecalculateAsync(false, default));
        Assert.Equal(4, await db.Assessments.CountAsync());
        var previous = await db.Assessments.AsNoTracking().SingleAsync(a => a.Id == first.Id);
        Assert.Equal(first.AssessedAtUtc, previous.AssessedAtUtc);
        Assert.Equal(first.Details.Findings, previous.Details.Findings);
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        await AccountTests.LoginEmployee(host, client);
        var list = WebUtility.HtmlDecode(await client.GetStringAsync("/"));
        Assert.Contains("E · niesprawny", list);
        Assert.DoesNotContain("D · wymaga naprawy", list);
        var page = WebUtility.HtmlDecode(await client.GetStringAsync($"/Report/{first.ReportId}"));
        Assert.Contains("Historia ocen", page);
        Assert.Contains("D · wymaga naprawy", page);
        Assert.Contains("DISK-NVME-SPARE", page);
        Assert.Contains("bit 0 = 1", page);
        Assert.Contains("Brakujące dane", page);
        Assert.Contains("nie oceniono", page);
        Assert.Contains("Ocena wspiera rzeczoznawcę i nie zastępuje jego decyzji.", page);
    }

    [PostgreSqlFact]
    public async Task GroupUsesIndependentAcDevicesAndPersistsOriginalStatistics()
    {
        async Task<Guid> Measure(Guid device, int score, int ac = 1, string version = "2.0", string status = "Completed")
        {
            Guid reportId = Guid.CreateVersion7();
            var data = Changed(root =>
            {
                root["reportId"] = reportId;
                var keys = root["inventory"]!["identifiers"]!;
                keys["serialNumber"]!["value"] = "TEST-" + device.ToString("N");
                keys["smbiosUuid"]!["value"] = device.ToString();
                var test = root["benchmarks"]!["results"]![0]!;
                test["methodId"] = "CPU-MT";
                test["unit"] = "units/s";
                test["methodVersion"] = version;
                test["status"] = status;
                test["median"] = score;
                test["context"]!["power"]!["acLineStatus"] = ac;
            });
            Assert.Equal(ImportStatus.Imported, (await Import(data)).Status);
            return reportId;
        }
        var repeated = Guid.NewGuid();
        await Measure(repeated, 90);
        await Measure(repeated, 110);
        await Measure(Guid.NewGuid(), 50);
        await Measure(Guid.NewGuid(), 60);
        await Measure(Guid.NewGuid(), 120);
        await Measure(Guid.NewGuid(), 999, ac: 0);
        await Measure(Guid.NewGuid(), 999, version: "1.0");
        await Measure(Guid.NewGuid(), 999, status: "Failed");
        var subject = Guid.NewGuid();
        var study = await Measure(subject, 65);
        await Measure(subject, 80);
        await Measure(Guid.NewGuid(), 130);

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await scope.ServiceProvider.GetRequiredService<AssessmentService>().RecalculateAsync(false, default);
        var history = await db.Assessments.AsNoTracking().Where(a => a.ReportId == study).OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(2, history.Count);
        var old = Assert.Single(history[0].Details.Comparisons);
        Assert.Equal(4, old.Devices);
        Assert.Equal(80, old.GroupMedian);
        Assert.Null(old.Ratio);
        var current = Assert.Single(history[1].Details.Comparisons);
        Assert.Equal(5, current.Devices);
        Assert.Equal(100, current.GroupMedian);
        Assert.Equal(65, current.Ratio);
        Assert.Contains(history[1].Details.Findings, f => f.RuleId == "CPU-GROUP" && f.Impact == Impact.Warning);
    }
}
