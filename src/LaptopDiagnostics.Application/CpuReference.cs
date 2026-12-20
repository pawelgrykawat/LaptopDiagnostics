using LaptopDiagnostics.Domain;

namespace LaptopDiagnostics.Application;

public sealed record ReferencePoint(Guid DeviceId, string Cpu, string Method, string Version,
    string Unit, double Score, bool OnAc, bool Completed);

public sealed class CpuReference
{
    private readonly ILookup<(string Cpu, string Method, string Version, string Unit), (Guid Device, double Score)> groups;

    public CpuReference(IEnumerable<ReferencePoint> points)
    {
        groups = points.Where(p => p.OnAc && p.Completed && !string.IsNullOrWhiteSpace(p.Cpu) && double.IsFinite(p.Score))
            .GroupBy(p => (Group: (Normalize(p.Cpu), p.Method, p.Version, p.Unit), p.DeviceId))
            .ToLookup(g => g.Key.Group, g => (g.Key.DeviceId, Median(g.Select(p => p.Score))));
    }

    private static string Normalize(string? name) =>
        string.Join(" ", (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    private static double Median(IEnumerable<double> scores)
    {
        var sorted = scores.Order().ToArray();
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : sorted[mid - 1] / 2 + sorted[mid] / 2;
    }

    public CpuComparison Compare(Guid? device, string? cpu, CpuTest test)
    {
        string name = Normalize(cpu);
        string group = (name.Length == 0 ? "Nieustalony procesor" : name) + " · zasilanie sieciowe";
        string? reason = test switch
        {
            { Completed: false } => "Test nieukończony",
            { OnAc: false } => "Badanie na baterii",
            { OnAc: null } => "Nieustalone zasilanie",
            { Score: null } => "Brak mediany badania",
            _ when name.Length == 0 => "Brak nazwy procesora",
            _ when device == null => "Raport oczekuje na przypisanie do urządzenia",
            _ => null
        };
        double? ratio = null, median = null;
        int count = 0;
        if (reason == null)
        {
            var peers = groups[(name, test.Method, test.Version, test.Unit)]
                .Where(p => p.Device != device).Select(p => p.Score).ToArray();
            count = peers.Length;
            if (count > 0) median = Median(peers);
            if (count < AssessmentRuleSet.MinDevices) reason = "Za mało danych do porównania";
            else if (median is not > 0) reason = "Niedodatnia mediana grupy";
            else
            {
                double score = test.Score!.Value;
                double r = Math.Abs(score) <= double.MaxValue / 100
                    ? 100 * score / median.Value : score / median.Value * 100;
                if (double.IsFinite(r)) ratio = r;
                else reason = "Wynik poza zakresem obliczeń";
            }
        }
        return new(test.Method, test.Version, test.Unit, group, count, median, test.Score, ratio, reason);
    }
}
