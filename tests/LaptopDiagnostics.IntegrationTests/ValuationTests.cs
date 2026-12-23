using System.Net;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace LaptopDiagnostics.IntegrationTests;

public sealed partial class ReportImportTests
{
    [PostgreSqlFact]
    public async Task EmployeeCannotTrainOrChangePricingRules()
    {
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        await AccountTests.LoginEmployee(host, client);
        var page = await client.GetStringAsync("/Market");
        Assert.Contains("Model wyceny", page);
        Assert.DoesNotContain("Przelicz model</button>", page);
        foreach (var handler in new[] { "Train", "Rules" })
        {
            using var response = await AccountTests.Post(client, $"/Market?handler={handler}", new() { ["days"] = "180" });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [PostgreSqlFact]
    public async Task TrainingQuoteDecisionsRetrainingAndWithdrawalPreserveHistory()
    {
        var report = Changed(root =>
        {
            var inv = root["inventory"]!;
            inv["processors"]!["items"]![0]!["name"]!["value"] = "Intel(R) Core(TM) i5-8350U CPU @ 1.70GHz";
            inv["memory"]!["moduleTotal"]!["value"]!["bytes"] = "17179869184";
            inv["disks"]!["disks"]!["items"]![0]!["size"]!["value"]!["bytes"] = "512000000000";
        });
        Assert.Equal(ImportStatus.Imported, (await Import(report)).Status);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var pricing = scope.ServiceProvider.GetRequiredService<ValuationService>();
        var id = await db.Reports.Select(r => r.ReportId).SingleAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        // Unflagged fixtures exist only in this rolled-back transaction on the test database.
        await using var transaction = await db.Database.BeginTransactionAsync();
        using var probeScope = services.CreateScope();
        await using var factory = WebTests.CreateHost();
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(collection =>
        {
            // The health probe opens and closes its own connection outside the fixture transaction.
            collection.AddScoped(_ => probeScope.ServiceProvider.GetRequiredService<IDatabaseProbe>());
            collection.AddScoped(_ =>
            {
                var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options;
                var context = new AppDbContext(options);
                context.Database.UseTransaction(transaction.GetDbTransaction());
                return context;
            });
        }));
        using var client = WebTests.Client(host);
        var actor = await AccountTests.LoginEmployee(host, client);
        var batch = new MarketImportBatch { UserId = actor.Id, Source = "OLX", Channel = MarketChannel.Paste, ParserVersion = MarketParser.Version };
        for (int i = 0; i < 80; i++)
            batch.Observations.Add(Assert.Single(MarketParser.Paste(
                $"Laptop Dell Latitude i5-8350U 16GB 512GB SSD test-{i}\n{1000 + i} zł\nStan Używany", "OLX").Rows));
        var excluded = Assert.Single(MarketParser.Paste("Dell Latitude i5-8350U 16GB uszkodzony\n900 zł\nStan Używany", "OLX").Rows);
        batch.Observations.Add(excluded);
        var old = today.AddDays(-181).ToString("yyyy-MM-dd");
        var prior = today.AddDays(-1).ToString("yyyy-MM-dd");
        var other = MarketParser.Csv($"""
            tytuł;cena;waluta;stan;źródło;data
            Dell Latitude i5-8350U 16GB stary;1250;PLN;B;OLX;{old}
            Laptop Dell Latitude i5-8350U 16GB 512GB SSD test-0;850;PLN;B;OLX;{prior}
            Dell Latitude i5-8350U bez pamięci;1450;PLN;A;OLX;{prior}
            Dell Latitude i5-8350U 16GB nowy;2500;PLN;nowy;OLX;{prior}
            Dell Latitude i5 16GB;1240;PLN;C;OLX;{prior}
            """);
        Assert.Equal(5, other.Rows.Count);
        batch.Observations.AddRange(other.Rows);
        var demo = new MarketImportBatch { Source = "Pokaz", Channel = MarketChannel.Synthetic, ParserVersion = MarketParser.Version };
        demo.Observations.AddRange(MarketParser.Demo().Rows.Take(100));
        db.MarketBatches.AddRange(batch, demo);
        await db.SaveChangesAsync();
        var show = await pricing.Train(true, 180, null, default);
        Assert.True(show.Synthetic);
        Assert.All(show.Snapshot.Sample, p => Assert.Equal("Pokaz", p.Source));
        var first = await pricing.Train(false, 180, null, default);
        Assert.DoesNotContain(first.Snapshot.Sample, p => p.Source == "Pokaz" || p.Key == excluded.Id.ToString());
        Assert.Equal(80, first.Snapshot.Sample.Count(p => batch.Observations.Any(o => o.Id.ToString() == p.Key)));
        Assert.DoesNotContain(first.Snapshot.Sample, p => other.Rows.Any(o => o.Id.ToString() == p.Key));
        string page = $"/Report/{id}";
        using var quoted = await AccountTests.Post(client, page + "?handler=Quote", new());
        Assert.Equal(HttpStatusCode.Redirect, quoted.StatusCode);
        var v = await db.Valuations.AsNoTracking().SingleAsync();
        Assert.Equal(first.Id, v.ModelId);
        Assert.Equal(5, v.Result.Comparables.Length);
        async Task<string> Export(HttpClient browser)
        {
            using var response=await AccountTests.Post(browser,page+"?handler=Pdf",new());
            response.EnsureSuccessStatusCode();
            return string.Concat(Pages(await response.Content.ReadAsByteArrayAsync()));
        }
        Assert.Contains("WYCENANIEZATWIERDZONA",await Export(client));
        var html = WebUtility.HtmlDecode(await client.GetStringAsync(page));
        Assert.Contains("Przedział 80%", html);
        Assert.Contains("Podobne oferty · 5", html);
        using var approved = await AccountTests.Post(client, page + "?handler=Price", new() { ["proposal"] = v.Id.ToString(), ["action"] = "approve" });
        Assert.Equal(HttpStatusCode.Redirect, approved.StatusCode);
        Assert.Single(await db.Decisions.ToListAsync());
        Assert.DoesNotContain(await pricing.Data(false, 180, today, default), p => p.Correction);
        const decimal price = 812.34m;
        await Assert.ThrowsAsync<PricingException>(() => pricing.Decide(id, v.Id, actor.Id, price, " ", default));
        using var corrected = await AccountTests.Post(client, page + "?handler=Price", new()
        {
            ["proposal"] = v.Id.ToString(),
            ["action"] = "correct",
            ["price"] = "812,34",
            ["reason"] = "Test korekty"
        });
        Assert.Equal(HttpStatusCode.Redirect, corrected.StatusCode);
        Assert.Contains("Test korekty", await client.GetStringAsync(page));
        Assert.Null(v.Result.VisualVersion);
        Assert.Contains("stan wizualny nie oceniony", v.Result.Warnings);
        var inspection = InspectionForm(0);
        inspection["cracked"] = "true";
        inspection["items[1].Rating"] = "Severe";
        using var inspected = await AccountTests.Post(client, page + "?handler=Inspect", inspection);
        Assert.Equal(HttpStatusCode.Redirect, inspected.StatusCode);
        Assert.Contains("Oględziny zmieniły się od ostatniej wyceny", WebUtility.HtmlDecode(await client.GetStringAsync(page)));
        var second = await pricing.Train(false, 180, null, default);
        var point = Assert.Single(second.Snapshot.Sample, p => p.Correction);
        Assert.Equal(price, point.Price);
        Assert.Equal("Wycena skorygowana", point.Source);
        var rules = await pricing.Rules(default);
        await pricing.SaveRules(new(rules.Battery + 1, 150, 250, 0.2m, DateTimeOffset.UtcNow, null), default);
        var next = await pricing.Quote(id, actor.Id, default);
        Assert.Equal(.94m, next.Result.Kv);
        Assert.Equal(1, next.Result.VisualVersion);
        Assert.Contains(next.Result.Adjustments, c => c.Amount == 350);
        Assert.Equal(Math.Max(0, Math.Round(next.Result.ModelPrice * .94m - next.Result.Adjustments.Sum(c => c.Amount), 2)), next.Result.Price);
        Assert.DoesNotContain("Oględziny zmieniły się", WebUtility.HtmlDecode(await client.GetStringAsync(page)));
        Assert.NotEqual(v.RulesId, next.RulesId);
        Assert.Equal(second.Id, next.ModelId);
        Assert.NotEqual(first.Id, second.Id);
        await Assert.ThrowsAsync<PricingException>(() => pricing.Decide(id, v.Id, actor.Id, null, null, default));
        var previous = await db.Valuations.AsNoTracking().SingleAsync(p => p.Id == v.Id);
        Assert.Equal(first.Id, previous.ModelId);
        Assert.Equal(v.Result.Price, previous.Result.Price);
        var decisions = await db.Decisions.AsNoTracking().OrderBy(d => d.Id).ToArrayAsync();
        Assert.Equal([v.Result.Price, price], decisions.Select(d => d.Price));
        Assert.Equal("Test korekty", decisions[1].Reason);
        Assert.All(decisions, d => Assert.Equal(actor.Id, d.AuthorId));
        Assert.True(await db.Audit.AnyAsync(a => a.Action == "CorrectValuation" && a.UserId == actor.Id && a.ObjectId == id));
        var device = Assert.Single(await new DeviceRegistry(db).SearchAsync(null, null, null, null, false, 1, default, true));
        Assert.Equal(price, device.ApprovedPrice);
        using var adminClient = WebTests.Client(host);
        var admin = await AccountTests.Create(host, AccountRules.Admin);
        using var login = await AccountTests.Login(adminClient, admin.UserName!);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        using var changed = await AccountTests.Post(adminClient, "/Market?handler=Rules", new()
        {
            ["battery"]="210", ["small"]="150", ["large"]="250", ["parts"]="0,25",
            ["screen"]="380", ["hinge"]="140", ["charger"]="85",
            ["minor"]="1", ["visible"]="5", ["severe"]="10", ["limit"]="25"
        });
        Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
        var latestRules = await pricing.Rules(default);
        Assert.Equal(admin.Id, latestRules.AuthorId);
        Assert.Equal("1.1", latestRules.Version);
        Assert.Equal(new VisualRates(1,5,10,25,380,140,85), latestRules.Visual);
        using var revised = await AccountTests.Post(adminClient, page+"?handler=Inspect", InspectionForm(1));
        Assert.Equal(HttpStatusCode.Redirect, revised.StatusCode);
        Assert.True(await db.Inspections.AnyAsync(i=>i.Version==2 && i.AuthorId==admin.Id));
        var pdf = await Export(adminClient);
        Assert.Contains("Testkorekty",pdf);
        Assert.Contains("812,34",pdf);
        Assert.Contains("Wersja2",pdf);
        Assert.Contains("Podobnaoferta",pdf);
        Assert.DoesNotContain("WYCENANIEZATWIERDZONA",pdf);
        batch.WithdrawnUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<PricingException>(() => pricing.Quote(id, actor.Id, default));
        await transaction.RollbackAsync();
    }
}
