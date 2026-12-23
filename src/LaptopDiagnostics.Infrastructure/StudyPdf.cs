using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using static LaptopDiagnostics.Infrastructure.ReportView;
using C = LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Infrastructure;

public sealed class StudyPdf
{
    private const string Ink = "#15304A", Teal = "#006D68", Muted = "#445E72", Pale = "#EFF5F7";
    private const string Readout = "odczytane z systemu", Measured = "zmierzone przez agenta",
        Manual = "wprowadzone ręcznie", Calculated = "wyliczone przez system";
    private readonly PdfInput data;
    private readonly C.DiagnosticReport report;
    private int stripe;

    static StudyPdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.UseSystemFonts = false;
        var assembly = typeof(StudyPdf).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".ttf")))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            FontManager.RegisterFontFromStream(stream);
        }
    }

    private StudyPdf(PdfInput input) => (data, report) = (input, input.Report);

    public static byte[] Render(PdfInput input)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("pl-PL");
            var document = new StudyPdf(input);
            return Document.Create(root => root.Page(document.Page)).GeneratePdf();
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    private static string Date(DateTimeOffset date) => date.UtcDateTime.ToString("dd.MM.yyyy HH:mm 'UTC'");
    private static string Money(decimal value) => $"{value:N2} zł";

    private void Page(PageDescriptor page)
    {
        page.Size(PageSizes.A4);
        page.MarginHorizontal(38);
        page.MarginVertical(30);
        page.DefaultTextStyle(s => s.FontFamily("Lato", "Noto Sans Symbols 2").FontSize(10).FontColor(Ink));
        page.Header().PaddingBottom(10).BorderBottom(2).BorderColor(Teal).PaddingBottom(6).Row(r =>
        {
            r.RelativeItem().Text("LaptopDiagnostics").Bold().FontColor(Teal).FontSize(13);
            r.AutoItem().AlignBottom().Text($"BADANIE   /   {data.Code}").Bold().FontSize(9);
        });
        page.Footer().PaddingTop(10).BorderTop(1).BorderColor("#BDCDD5").PaddingTop(6).Row(r =>
        {
            r.RelativeItem().Text($"{data.Code}    /    Agent {report.Agent.Version}    ·    Schemat {report.SchemaVersion}    ·    Ocena {data.Assessment?.RuleVersion ?? "—"}    ·    Model {data.Model ?? "—"}").FontSize(8).FontColor(Muted);
            r.AutoItem().Text(t => { t.CurrentPageNumber().Bold(); t.Span(" / "); t.TotalPages(); });
        });
        page.Content().Column(c =>
        {
            c.Item().Text("Raport z badania laptopa").FontSize(23).Bold();
            c.Item().PaddingVertical(5).Text($"Badanie {Date(report.CreatedAtUtc)}     /     Wygenerowano {Date(data.Generated)}").FontColor(Muted);
            c.Item().Text($"Pracownik importujący · {data.Importer}");
            c.Item().PaddingTop(9).Background(Pale).Padding(8).Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(8.7f));
                t.Span("POCHODZENIE DANYCH    ").Bold().FontColor(Teal);
                t.Span($"01  {Readout}     /     02  {Measured}\n03  {Manual}     /     04  {Calculated}     /     ⚠  wymaga weryfikacji");
            });
            foreach (Action<ColumnDescriptor> section in new Action<ColumnDescriptor>[] {
                Inventory,ConfigurationRows,External,Assessment,Inspection,Battery,Drives,Temperatures,Benchmarks,Comparison,Pricing })
                c.Item().EnsureSpace(90).Column(section);
        });
    }

    private void Section(ColumnDescriptor c, string title, string origin)
    {
        stripe = 0;
        var code = origin switch { Readout => "01", Measured => "02", Manual => "03", _ => "04" };
        c.Item().PaddingTop(11).PaddingBottom(5).Row(r =>
        {
            r.RelativeItem().Text(title).Bold().FontSize(14);
            r.AutoItem().AlignMiddle().Text($"{code}   /   {origin}").FontSize(8.5f).Bold().FontColor(Teal);
        });
    }

    private void Line(ColumnDescriptor c, string key, string text, float labelWidth = 120)
    {
        // Keep ordinary rows together. Long free text flows in bounded continuation rows.
        var value = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        var uuid = report.Inventory.Identifiers.SmbiosUuid.Value;
        if (!string.IsNullOrWhiteSpace(uuid) && uuid.Length > 4)
            value = value.Replace(uuid, DeviceHistory.Mask(uuid), StringComparison.OrdinalIgnoreCase);
        do
        {
            int length = Math.Min(700, value.Length);
            if (length < value.Length)
            {
                int space = value.LastIndexOf(' ', length);
                if (space > 400) length = space;
                if (char.IsHighSurrogate(value[length - 1])) length--;
            }
            var part = value[..length];
            c.Item().ShowEntire().Background(stripe++ % 2 == 0 ? Pale : "#FFFFFF").PaddingHorizontal(7).PaddingVertical(3.5f).Row(r =>
            {
                r.ConstantItem(labelWidth).PaddingRight(7).Text(key).Bold().FontColor(Muted);
                r.RelativeItem().Text(part);
            });
            value = value[length..].TrimStart();
            key = "ciąg dalszy";
        } while (value.Length > 0);
    }

    private void Inventory(ColumnDescriptor c)
    {
        var i = report.Inventory;
        Section(c, "Urządzenie", Readout);
        var config = Configuration(i).Take(2).ToArray();
        Line(c, "Producent i model", $"{Read(i.Device.Manufacturer)} · {Read(i.Device.Model)}");
        Line(c, "Rodzina", Read(i.Device.SystemFamily));
        Line(c, "Numer seryjny", Read(i.Identifiers.SerialNumber));
        var uuid = i.Identifiers.SmbiosUuid;
        Line(c, "SMBIOS UUID", uuid.TryGetValue(out var id) ? DeviceHistory.Mask(id) : State(uuid.Status));
        Line(c, "Windows", config[1].Value);
    }

    private void ConfigurationRows(ColumnDescriptor c)
    {
        var i = report.Inventory;
        var config = Configuration(i);
        Section(c, "Konfiguracja", Readout);
        foreach (var row in config.Skip(2)) Line(c, row.Label == "Dysk" ? "Dysk wewnętrzny" : row.Label, row.Value);
    }

    private void External(ColumnDescriptor c)
    {
        var i = report.Inventory;
        var external = i.Disks.Disks.Items.Where(d => d.Role != C.DiskRole.Internal).ToArray();
        if (external.Length > 0)
        {
            Section(c, "Podłączone nośniki", Readout);
            foreach (var d in external) Line(c, DiskRoleLabel(d.Role), $"{Read(d.FriendlyName)} · {Read(d.Size)}");
        }
    }

    private void Assessment(ColumnDescriptor c)
    {
        Section(c, "Ocena techniczna", Calculated);
        if (data.Assessment is not { } a) { Line(c, "Ocena", Missing); return; }
        var (label, color) = a.Grade switch
        {
            TechnicalGrade.A => ("A · bardzo dobry", Teal),
            TechnicalGrade.B => ("B · dobry", "#205C98"),
            TechnicalGrade.C => ("C · dostateczny", "#91500B"),
            TechnicalGrade.D => ("D · wymaga naprawy", "#A83228"),
            TechnicalGrade.E => ("E · niesprawny", "#812139"),
            _ => ("Niezweryfikowany", Muted)
        };
        c.Item().Background(color).Padding(8).Row(r =>
        {
            r.RelativeItem().Text(label).FontColor("#FFFFFF").Bold().FontSize(14);
            r.AutoItem().AlignMiddle().Text($"Reguły {a.RuleVersion}   /   {Date(a.AssessedAtUtc)}").FontColor("#FFFFFF").FontSize(9);
        });
        foreach (var f in a.Details.Findings.OrderByDescending(f => f.Impact))
            Line(c, f.Impact == Impact.Warning ? "Ostrzeżenie" : $"Klasa {f.Impact}",
                FindingText(f) + (f.Threshold.Length > 0 ? $" · próg {f.Threshold}{f.Unit}" : ""));
        if (a.Details.Findings.Count == 0) Line(c, "Ustalenia", "Brak ustaleń");
        foreach (var m in a.Details.Missing) Line(c, "Brakujące dane", m);
        foreach (var n in a.Details.Notes) Line(c, "Uwagi", n);
        c.Item().PaddingTop(5).Text("Ocena wspiera rzeczoznawcę i nie zastępuje jego decyzji").FontColor(Muted).FontSize(9);
    }

    private void Inspection(ColumnDescriptor c)
    {
        Section(c, "Oględziny", Manual);
        if (data.Inspection is not { } v) { Line(c, "Stan wizualny", "Nie wykonano oględzin"); return; }
        Line(c, $"Wersja {v.Version}", $"{data.Author(v.AuthorId)} · {Date(v.CreatedUtc)}");
        if (!v.Assessed) Line(c, "Stan wizualny", "Nie wykonano oględzin");
        foreach (var i in v.Items)
        {
            var grade = i.Rating switch
            {
                Damage.Minor => "Drobne",
                Damage.Visible => "Wyraźne",
                Damage.Severe => "Poważne",
                Damage.None => "Bez uszkodzeń",
                _ => "Nie oceniono"
            };
            Line(c, VisualAssessment.Label(i.Part), grade + (i.Comment == null ? "" : " · " + i.Comment));
        }
        List<string> flags = [];
        if (v.Swollen) flags.Add("Spuchnięta bateria · " + VisualAssessment.Safety);
        if (v.Cracked) flags.Add("Pęknięta matryca");
        if (v.BrokenHinge) flags.Add("Uszkodzony zawias");
        if (v.MissingCharger) flags.Add("Brak zasilacza");
        Line(c, "Usterki krytyczne", string.Join(" · ", flags.DefaultIfEmpty("Nie zaznaczono")));
        Line(c, "Uwagi", v.Notes ?? "—");
    }

    private void Battery(ColumnDescriptor c)
    {
        var d = report.Diagnostics;
        var battery = d.Battery;
        Section(c, "Bateria", Readout);
        foreach (var b in battery.Batteries)
        {
            var unit = b.Relative.TryGetValue(out var relative) ? relative ? " jedn. względnych" : " mWh" : " (jednostka nieustalona)";
            Line(c, "Bateria", $"{Read(b.Manufacturer)} · {Read(b.DeviceName)} · kondycja {Read(b.Health, " %")} · cykle {Read(b.Cycles)}");
            Line(c, "Pojemność", $"projektowa {Read(b.Design, unit)} · pełna {Read(b.Full, unit)}");
        }
        foreach (var e in battery.Estimates) Line(c, "Naładowanie", Read(e, " %"));
        foreach (var state in battery.Problems.Select(e => Read(e)).Distinct()) Line(c, "Stan odczytu", state);
        if (stripe == 0) Line(c, "Stan odczytu", Missing);
    }

    private void Drives(ColumnDescriptor c)
    {
        var d = report.Diagnostics;
        Section(c, "Stan dysków", Readout);
        foreach (var disk in d.DiskHealth.Where(h => AssessmentMapping.Internal(h.Disk)))
        {
            Line(c, DiskRoleLabel(disk.Disk.Role), $"{Read(disk.Disk.FriendlyName)} · stan wg Windows: {DiskHealthStatus(disk.Disk.HealthStatus)}");
            if (disk.Smart?.TryGetValue(out var s) == true && s != null)
            {
                Line(c, "NVMe SMART", $"Zużycie {s.Used}% · czas pracy {s.Hours} h · błędy integralności {s.MediaErrors}" +
                    (disk.Smart.Quality == C.ReadingQuality.Suspect ? " ⚠ wymaga weryfikacji" : ""));
                Line(c, "Alarmy SMART", Warnings(s.Warning));
            }
            else Line(c, "NVMe SMART", State(disk.Smart?.Status ?? C.ReadingStatus.NotAvailable));
            if (disk.Storage.TryGetValue(out var counters) && counters is { Count: > 0 })
            {
                foreach (var (key, value) in counters.Where(p => p.Key is "Wear" or "PowerOnHours"))
                    Line(c, "Windows Storage", key == "Wear" ? "Zużycie " + Read(value, " %") : "Czas pracy " + Read(value, " h"));
            }
            else Line(c, "Windows Storage", State(disk.Storage.Status));
        }
        if (stripe == 0) Line(c, "Stan odczytu", Missing);
    }

    private void Temperatures(ColumnDescriptor c)
    {
        var d = report.Diagnostics;
        Section(c, "Temperatury", Measured);
        foreach (var (label, value) in TemperatureRows(d.Temperatures))
            Line(c, label, value, labelWidth: 175);
        foreach (var disk in d.DiskHealth.Where(h => AssessmentMapping.Internal(h.Disk)))
        {
            if (disk.Smart?.TryGetValue(out var s) == true && s != null)
                Line(c, "NVMe", $"{Read(disk.Disk.FriendlyName)} · {Read(s.Celsius, " °C")}");
            else if (disk.Storage.TryGetValue(out var fields) && fields != null && fields.TryGetValue("Temperature", out var temp))
                Line(c, "Windows Storage", $"{Read(disk.Disk.FriendlyName)} · {Read(temp, " °C")}");
        }
        if (stripe == 0) Line(c, "Odczyty", Missing);
    }

    private void Benchmarks(ColumnDescriptor c)
    {
        Section(c, "Wyniki benchmarków", Measured);
        foreach (var b in report.Benchmarks.Results)
        {
            var median = b.Median.HasValue ? $"{b.Median:0.##} {BenchmarkUnit(b.Unit)}" : b.MethodId == "RAM-INT" ? "test integralności" : Missing;
            var spread = b.RelativeSpread.HasValue ? $"{100 * b.RelativeSpread:0.##}%" : "—";
            var result = b.MethodId == "RAM-INT" ? "test integralności" : $"mediana {median} · rozrzut {spread}";
            Line(c, $"{b.MethodId} · {b.MethodVersion}", $"{BenchmarkState(b)} · {result} · {Power(b.Context.Power)}");
            foreach (var check in b.Checks ?? [])
                Line(c, Pattern(check.Pattern), $"{CheckedMemory(check.CheckedBytes)} · niezgodności {check.Mismatches}");
        }
        if (stripe == 0) Line(c, "Wyniki", report.Benchmarks.Status == C.BenchmarkRunStatus.Failed ? "Błąd" : Missing);
    }

    private void Comparison(ColumnDescriptor c)
    {

        Section(c, "Porównanie z grupą", Calculated);
        foreach (var b in data.Assessment?.Details.Comparisons ?? [])
            Line(c, $"{b.Method} · {b.Version}", b.Ratio.HasValue ?
                $"{b.Ratio:0.##}% mediany · mediana {b.GroupMedian:0.##} {BenchmarkUnit(b.Unit)} · urządzenia {b.Devices}" : "Za mało danych" + (b.Reason == null || b.Reason.StartsWith("Za mało") ? "" : " · " + b.Reason));
        if (stripe == 0) Line(c, "Grupa CPU", "Za mało danych");
    }

    private void Pricing(ColumnDescriptor c)
    {
        Section(c, "Wycena", Calculated);
        if (data.Quote is not { } q) { Line(c, "Cena", "Nie wykonano wyceny"); return; }
        var v = q.Result;
        var decision = data.Decisions.LastOrDefault();
        c.Item().Background(decision == null ? "#954315" : Teal).Padding(9)
            .Text($"{(decision == null ? "WYCENA NIEZATWIERDZONA" : "Cena zatwierdzona")}   /   {Money(decision?.Price ?? v.Price)}")
            .Bold().FontSize(14).FontColor("#FFFFFF");
        Line(c, "Propozycja", $"{Money(v.Price)} · {v.Variant} · {Date(q.CreatedUtc)}");
        Line(c, "Przedział 80%", $"{Money(v.Lower)} – {Money(v.Upper)} · pewność {v.Confidence}");
        Line(c, "Wersje", $"Model {data.Model} · reguły {data.Rules} nr {q.RulesId} · ocena nr {q.AssessmentId} · oględziny {v.VisualVersion?.ToString() ?? "—"}");
        Line(c, "Dane rynkowe", data.MarketDates ?? Missing);
        if (q.AssessmentId != data.Assessment?.Id || v.VisualVersion != data.Inspection?.Version)
            Line(c, "Uwaga", "Wycena bazuje na wcześniejszej ocenie lub wersji oględzin.");
        Line(c, "Cena bazowa", Money(v.BasePrice));
        foreach (var part in v.Contributions) Line(c, part.Feature, Money(part.Amount));
        Line(c, "Cena modelu", Money(v.ModelPrice));
        Line(c, "Korekty", $"kv {v.Kv} · kt {v.Kt} · koszty napraw Cr {Money(v.Adjustments.Sum(a => a.Amount))}");
        if (v.Kv < 1) Line(c, "Stan wizualny", $"Łączne potrącenie po ograniczeniu · {(1 - v.Kv) * 100:0.##}%");
        if (v.Kt != 1) Line(c, "Stan techniczny", $"Wariant {v.Variant} · mnożnik {v.Kt}");
        if (v.Comparables.Length == 0) Line(c, "Podobne oferty", Missing);
        foreach (var cut in v.Discounts ?? []) Line(c, "Stan wizualny", $"{cut.Part} · −{cut.Percent}% przed limitem");
        foreach (var cost in v.Adjustments) Line(c, "Koszt naprawy", $"{Money(cost.Amount)} · {cost.Reason} · {cost.Source}");
        foreach (var warning in v.Warnings) Line(c, "Ostrzeżenie", warning);
        foreach (var o in v.Comparables.Take(5)) Line(c, "Podobna oferta", $"{Money(o.Price)} · {o.Title} · {o.Source} · {o.Date:dd.MM.yyyy}" + (o.OutsideIqr ? " · poza IQR" : ""));
        if (data.Decisions.Length == 0) return;
        c.Item().EnsureSpace(85).Column(history =>
        {
            Section(history, "Historia decyzji i korekt", Manual);
            decimal prior = v.Price;
            foreach (var d in data.Decisions)
            {
                Line(history, d.Reason == null ? "Zatwierdzenie" : "Korekta",
                    $"{Money(prior)} → {Money(d.Price)} · {data.Author(d.AuthorId)} · {Date(d.CreatedUtc)} · {d.Reason}");
                prior = d.Price;
            }
        });
    }
}
