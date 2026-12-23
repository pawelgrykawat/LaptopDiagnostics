using System.Net;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LaptopDiagnostics.IntegrationTests;

public sealed partial class ReportImportTests
{
    private static Dictionary<string, string> InspectionForm(int previous)
    {
        var form = Enumerable.Range(0, 8).ToDictionary(i => $"items[{i}].Rating", i => i == 0 ? "Visible" : "Unassessed");
        form["previous"] = previous.ToString();
        return form;
    }

    [PostgreSqlFact]
    public async Task InspectionHistoryValidationAndRecalculation()
    {
        await Import(Sample);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var report = await db.Reports.SingleAsync();
        string page = $"/Report/{report.ReportId}";
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        using var anonymous = await client.PostAsync(page + "?handler=Inspect", new FormUrlEncodedContent(InspectionForm(0)));
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        var user = await AccountTests.LoginEmployee(host, client);
        Assert.Contains("Brak oględzin", WebUtility.HtmlDecode(await client.GetStringAsync("/")));
        async Task<HttpStatusCode> Save(int previous, int length)
        {
            var form = InspectionForm(previous);
            form["items[0].Comment"] = new string('x', length);
            if (previous == 1) form["swollen"] = "true";
            using var response = await AccountTests.Post(client, page + "?handler=Inspect", form);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.BadRequest, await Save(0, 501));
        Assert.Equal(HttpStatusCode.Redirect, await Save(0, 500));
        Assert.Equal(HttpStatusCode.Conflict, await Save(0, 1));
        Assert.Equal(HttpStatusCode.Redirect, await Save(1, 4));
        var entries = await db.Inspections.OrderBy(i => i.Version).ToArrayAsync();
        Assert.Equal([1, 2], entries.Select(i => i.Version));
        Assert.Equal(500, entries[0].Items[0].Comment!.Length);
        Assert.All(entries, v => Assert.True(v.Manual && v.AuthorId == user.Id));
        Assert.Equal(3, await db.Assessments.CountAsync());
        await scope.ServiceProvider.GetRequiredService<AssessmentService>().RecalculateAsync(false, default);
        var latest = await db.Assessments.OrderByDescending(a => a.Id).FirstAsync();
        Assert.Equal(2, latest.Details.VisualVersion);
        Assert.Contains(latest.Details.Findings, f => f.Description == VisualAssessment.Safety);
        Assert.DoesNotContain("Brak oględzin", WebUtility.HtmlDecode(await client.GetStringAsync("/")));
        var html = WebUtility.HtmlDecode(await client.GetStringAsync(page));
        Assert.Contains(VisualAssessment.Safety, html);
        Assert.Contains("Poprzednio", html);
    }
}
