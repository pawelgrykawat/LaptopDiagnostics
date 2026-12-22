using LaptopDiagnostics.Application;
using LaptopDiagnostics.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Web;

internal static class PricingCommand
{
    internal static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        var pricing = services.GetRequiredService<ValuationService>();
        var db = services.GetRequiredService<AppDbContext>();
        try
        {
            if (args is ["train-model"] or ["train-model", "--demo"])
            {
                bool demo = args.Length == 2;
                Console.WriteLine($"Źródło: {(demo ? "syntetyczne" : "rzeczywiste")}. Obserwacje przed filtrami: {await db.MarketObservations.CountAsync(o => o.IsSynthetic == demo)}");
                var m = await pricing.Train(demo, 180, null, default);
                var s = m.Snapshot;
                Console.WriteLine($"Model {m.Id}, n={m.Count}/{s.Sample.Length}, λ={s.Fit.Lambda}, σ={s.Fit.Sigma}, {s.Metrics}");
                for (int i = 0; i < s.Names.Length; i++)
                    Console.WriteLine($"{s.Names[i]}: {(Math.Exp(s.Fit.Beta[i] / s.Fit.Scales[i]) - 1) * 100:F2}%");
                return 0;
            }
            if (args is not ["value-reports"]) return 1;
            var reports = await db.Reports.OrderBy(r => r.CreatedAtUtc)
                .Select(r => new { r.ReportId, r.Snapshot.Manufacturer, r.CreatedAtUtc }).ToArrayAsync();
            foreach (var r in reports)
            {
                Console.WriteLine($"{r.Manufacturer} · {r.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC");
                try
                {
                    var quote = await pricing.Quote(r.ReportId, null, default);
                    var v = quote.Result;
                    Console.WriteLine($"Baza {v.BasePrice}, model {v.ModelPrice}, propozycja {v.Price}, {v.Lower}–{v.Upper}, {v.Confidence}, porównania {v.Comparables.Length}");
                    foreach (var c in v.Contributions.Where(c => c.Amount != 0)) Console.WriteLine($"{c.Feature}: {c.Amount}");
                    foreach (var a in v.Adjustments) Console.WriteLine($"{a.Reason}: {a.Amount}");
                    Console.WriteLine(string.Join(" · ", v.Warnings));
                }
                catch (PricingException ex) { Console.WriteLine(ex.Message); }
            }
            return 0;
        }
        catch (PricingException ex) { Console.WriteLine(ex.Message); return 1; }
    }
}
