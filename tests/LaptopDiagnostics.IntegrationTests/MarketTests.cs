using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static LaptopDiagnostics.IntegrationTests.AccountTests;

namespace LaptopDiagnostics.IntegrationTests;

public sealed class MarketTests
{
    [PostgreSqlFact]
    public async Task EmployeePreviewSelectionCsvDuplicatesAndWithdrawal()
    {
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Market")).StatusCode);
        var actor = await LoginEmployee(host, client);
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<MarketService>();
        var title = "Laptop HP EliteBook TEST-" + Guid.NewGuid().ToString("N");
        var query = db.MarketObservations.AsNoTracking().Where(o => o.Title == title);
        async Task Commit(HttpResponseMessage preview, int index)
        {
            var html = await preview.Content.ReadAsStringAsync();
            var ticket = Regex.Match(html, """name="ticket" value="([^"]+)""").Groups[1].Value;
            Assert.NotEmpty(ticket);
            using var result = await Post(client, "/Market?handler=Import", new() { ["ticket"] = ticket, ["selected"] = index.ToString() });
            Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        }
        using var page = await Post(client, "/Market?handler=Preview", new()
        { ["source"] = "OLX", ["text"] = $"{title}\n1200 zł\nLaptop Dell uszkodzony\n299 zł" });
        Assert.False(await query.AnyAsync());
        await Commit(page, 0);
        var row = await query.SingleAsync();
        Assert.False(row.IsSynthetic);
        var batch = await db.MarketBatches.AsNoTracking().SingleAsync(b => b.Id == row.BatchId);
        Assert.Equal(1, batch.Skipped);
        Assert.Equal(actor.Id, batch.UserId);
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var csv = $"tytuł;cena;waluta;stan;źródło;data\n{title};1200;PLN;A;OLX;{today}\n{title};1190;PLN;A;OLX;{today}";
        var form = await client.GetStringAsync("/Market");
        var token = Regex.Match(form, """name="__RequestVerificationToken"[^>]+value="([^"]+)""").Groups[1].Value;
        using var content = new MultipartFormDataContent
        {
            { new StringContent(token),"__RequestVerificationToken" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)),"csv","test.csv" }
        };
        using var upload = await client.PostAsync("/Market?handler=Preview", content);
        Assert.Single(await query.ToListAsync());
        await Commit(upload, 1);
        var duplicate = MarketParser.Csv(csv);
        var skipped = await service.ImportAsync(duplicate, [0, 1], actor.Id, default);
        Assert.Equal(2, skipped.Skipped);
        var history = await query.ToListAsync();
        Assert.Equal(2, history.Count);
        Assert.Single(history.Select(o => o.OfferKey).Distinct());
        foreach (var id in history.Select(o => o.BatchId).Append(skipped.Id))
        {
            using var response = await Post(client, "/Market?handler=Withdraw", new() { ["id"] = id.ToString() });
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.True(await db.MarketBatches.AnyAsync(b => b.Id == id && b.WithdrawnUtc != null));
            Assert.True(await db.Audit.AnyAsync(a => a.Action == "MarketWithdraw" && a.ObjectId == id && a.UserId == actor.Id));
        }
        Assert.Equal(2, await query.CountAsync());
    }

    [PostgreSqlFact]
    public async Task DemoIsSeparateAndLabelled()
    {
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        var user = await LoginEmployee(host, client);
        using var scope = host.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<MarketService>();
        var demo = MarketParser.Demo();
        Assert.Equal(300, demo.Rows.Count);
        Assert.All(demo.Rows, o => Assert.True(o.IsSynthetic));
        var batch = await service.ImportAsync(demo, [0, 1], null, default);
        Assert.Contains(await service.SummaryAsync(true, default), s => s.Source == "Pokaz");
        Assert.DoesNotContain(await service.SummaryAsync(false, default), s => s.Source == "Pokaz");
        Assert.Contains("Dane syntetyczne", await client.GetStringAsync("/Market?demo=true"));
        Assert.True(await service.WithdrawAsync(batch.Id, user.Id, default));
    }
}
