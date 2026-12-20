using LaptopDiagnostics.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace LaptopDiagnostics.Web;

internal static class AssessmentCommand
{
    internal static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        if (args is not (["reassess"] or ["reassess", "--missing-only"] or ["reassess", "--summary"]))
        {
            Console.Error.WriteLine("Użycie: reassess [--missing-only | --summary]");
            return 1;
        }
        using var stop = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; stop.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            if (args.Last() != "--summary")
            {
                var count = await services.GetRequiredService<AssessmentService>()
                    .RecalculateAsync(args.Last() == "--missing-only", stop.Token);
                Console.WriteLine($"Zapisano nowe oceny: {count}.");
                return 0;
            }

            var db = services.GetRequiredService<AppDbContext>();
            var rows = await db.Reports.OrderBy(r => r.CreatedAtUtc)
                .Select(r => new { r.Snapshot.Manufacturer, r.CreatedAtUtc,
                    Latest = db.Assessments.Where(a => a.ReportId == r.ReportId)
                        .OrderByDescending(a => a.AssessedAtUtc).ThenByDescending(a => a.Id).FirstOrDefault() })
                .ToListAsync(stop.Token);
            foreach (var row in rows)
            {
                var a = row.Latest;
                Console.WriteLine($"{row.Manufacturer} · {row.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC · {a?.Grade}");
                if (a == null) continue;
                foreach (var f in a.Details.Findings)
                    Console.WriteLine($"  {f.RuleId} · {f.Source} · {f.Value}{f.Unit}");
                foreach (var gap in a.Details.Missing) Console.WriteLine($"  {gap}");
                foreach (var c in a.Details.Comparisons)
                    Console.WriteLine($"  {c.Method} · n={c.Devices} · {c.Reason ?? $"{c.Ratio:F2}%"}");
            }
            return 0;
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("Przerwano operację."); return 1; }
        finally { Console.CancelKeyPress -= Cancel; }
    }
}
