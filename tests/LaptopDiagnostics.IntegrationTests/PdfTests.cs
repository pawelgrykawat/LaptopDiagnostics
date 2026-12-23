using System.Net;
using System.Text.RegularExpressions;
using LaptopDiagnostics.Application;
using LaptopDiagnostics.Domain;
using LaptopDiagnostics.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;
using C = LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.IntegrationTests;

public sealed partial class ReportImportTests
{
    private static string[] Pages(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        return pdf.GetPages().Select(p => Regex.Replace(p.Text, @"\s+", "")).ToArray();
    }

    private static PdfInput Study()
    {
        var report = DeviceHistory.Read(System.Text.Encoding.UTF8.GetString(Sample));
        return new(report, DateTimeOffset.UtcNow, "ąćęłńóśźż", null, null, null, [], [], null, null, null);
    }

    [Fact]
    public void PdfMissingSectionsAndPagination()
    {
        var input = Study();
        var report = input.Report with
        {
            Benchmarks = new(C.BenchmarkRunStatus.NotRun, []),
            Diagnostics = new(new([], [], []), [], [])
        };
        var pages = Pages(StudyPdf.Render(input with { Report = report }));
        var text = string.Concat(pages);
        foreach (var word in new[]{"ąćęłńóśźż","Urządzenie","Konfiguracja","Ocenatechniczna","Niewykonanooględzin",
            "Bateria","Standysków","Temperatury","Wynikibenchmarków","Niewykonanowyceny","SYNTHETIC-001","••••9ABC"})
            Assert.Contains(word, text);
        Assert.DoesNotContain(report.Inventory.Identifiers.SmbiosUuid.Value!, text, StringComparison.OrdinalIgnoreCase);
        for (int i = 0; i < pages.Length; i++)
        {
            Assert.Contains(input.Code, pages[i]);
            Assert.Contains($"{i + 1}/{pages.Length}", pages[i]);
        }
    }

    [Fact]
    public void PdfUsesReadableLabelsAndSummarizesTemperatureSamples()
    {
        var input = Study();
        const string windows = "Win32_PerfFormattedData_Counters_ThermalZoneInformation";
        const string acpi = "MSAcpi_ThermalZoneTemperature";
        var constant = C.HardwareReading<double>.Ok(windows, 43.05, quality: C.QualityReason.ConstantOverSamples);
        var denied = C.HardwareReading<double>.AccessDenied(acpi);
        var zones = new C.ThermalZone[]
        {
            new(windows, [constant, constant, constant]),
            new(acpi, [denied, denied, denied])
        };
        var benchmark = input.Report.Benchmarks.Results[0];
        var benchmarks = new C.BenchmarkResult[]
        {
            benchmark with { MethodId = "CPU-ST", Unit = "units/s" },
            benchmark with { MethodId = "RAM-INT", Checks =
                [new(C.MemoryPattern.Zero, 512L * 1024 * 1024, 0, [], TimeSpan.Zero),
                 new(C.MemoryPattern.Ones, 2L * 1024 * 1024 * 1024, 0, [], TimeSpan.Zero)] }
        };
        var finding = new Finding("POWER-EFFICIENCY", Impact.Warning, "CPU-ST, CPU-MT",
            "Tryb zasilania Windows podczas pomiaru", "Najlepsza efektywność energetyczna", "", "");
        var comparison = new CpuComparison("CPU-ST", "2.0", "units/s", "CPU", 5, 50, 45, 90, null);
        var assessment = new TechnicalAssessment(input.Report.ReportId, "1.1", TechnicalGrade.A, default,
            new([finding], [], [comparison], [], ""));
        var report = input.Report with
        {
            Diagnostics = input.Report.Diagnostics with { Temperatures = zones },
            Benchmarks = new(C.BenchmarkRunStatus.Recorded, benchmarks)
        };
        var text = string.Concat(Pages(StudyPdf.Render(input with { Report = report, Assessment = assessment })));

        Assert.Contains("Strefatermiczna—licznikWindows43,05°C·3próbki·wartośćstała⚠wymagaweryfikacji", text);
        Assert.Contains("Strefatermiczna—ACPIWymagauprawnieńadministratora·3próbki", text);
        Assert.Single(Regex.Matches(text, "43,05"));
        Assert.Single(Regex.Matches(text, "Strefatermiczna—ACPI"));
        Assert.DoesNotContain(windows, text);
        Assert.DoesNotContain(acpi, text);
        Assert.Contains("stanwgWindows:Sprawny", text);
        Assert.DoesNotContain("HealthStatus", text);
        Assert.Contains("mediana50jedn./s", text);
        Assert.DoesNotContain("units/s", text);
        Assert.Contains("512MiB·niezgodności0", text);
        Assert.Contains("2GiB·niezgodności0", text);
        Assert.Contains("ModułRAM1", text);
        Assert.Contains("bankA", text);
        Assert.Contains("TrybzasilaniaWindowspodczaspomiaru:Najlepszaefektywnośćenergetyczna(CPU-ST,CPU-MT)", text);
    }

    [Fact]
    public void TemperaturePresentationKeepsMixedStatusesAndRanges()
    {
        const string source = "MSAcpi_ThermalZoneTemperature";
        var samples = new C.HardwareReading<double>[]
        {
            C.HardwareReading<double>.Ok(source, 25.5),
            C.HardwareReading<double>.Ok(source, 115, quality: C.QualityReason.OutOfRange),
            C.HardwareReading<double>.Failed(source, "test"),
            C.HardwareReading<double>.Failed(source, "test"),
            C.HardwareReading<double>.AccessDenied(source)
        };
        var row = Assert.Single(ReportView.TemperatureRows([new(source, samples[..3]), new(source, samples[3..])]));
        Assert.Contains("25,5–115 °C", row.Value);
        Assert.Contains("Błąd (2 próbki)", row.Value);
        Assert.Contains("Wymaga uprawnień administratora (1 próbka)", row.Value);
        Assert.Contains("5 próbek", row.Value);
        Assert.Contains("liczba stref: 2", row.Value);
        Assert.Single(Regex.Matches(row.Value, "⚠"));
        Assert.Equal("Brak danych · 0 próbek", Assert.Single(ReportView.TemperatureRows([new(source, [])])).Value);
    }

    [Theory]
    [InlineData(0, "Sprawny")]
    [InlineData(1, "Ostrzeżenie")]
    [InlineData(2, "Uszkodzony")]
    [InlineData(5, "Nieznany")]
    [InlineData(9, "Nieznany (kod 9)")]
    public void DiskHealthStatusUsesTranslatedLabel(int code, string label)
    {
        Assert.Equal(label, ReportView.DiskHealthStatus(C.HardwareReading<int>.Ok("Test", code)));
        Assert.Equal("Wymaga uprawnień administratora", ReportView.DiskHealthStatus(C.HardwareReading<int>.AccessDenied("Test")));
    }

    [Fact]
    public void PdfLongListsAndParts()
    {
        var input = Study();
        var i = input.Report.Inventory;
        var modules = i.Memory.Modules;
        var disks = i.Disks.Disks;
        var inventory = i with
        {
            Memory = i.Memory with { Modules = modules with { Items = Enumerable.Repeat(modules.Items[0], 4).ToArray() } },
            Disks = i.Disks with { Disks = disks with { Items = Enumerable.Repeat(disks.Items[0], 3).ToArray() } }
        };
        var findings = Enumerable.Range(1, 30).Select(n => new Finding("X", Impact.E, "RAM-INT",
            $"Ustalenie-{n}", "1", ">0", "")).ToArray();
        var assessment = new TechnicalAssessment(input.Report.ReportId, "1.1", TechnicalGrade.E, default, new(findings, [], [], [], ""));
        var result = new Estimate(PricingFeatures.Agent(i), 1000, 1000, 250, 200, 300, "Niska", "Na części", 1, .25m,
            [], [], [], null, ["⚠ wymaga weryfikacji"]);
        var quote = new Valuation(input.Report.ReportId, 1, 1, 1, default, null, result);
        var bytes = StudyPdf.Render(input with { Report = input.Report with { Inventory = inventory }, Assessment = assessment, Quote = quote });
        var pages = Pages(bytes);
        Assert.True(pages.Length >= 3);
        var text = string.Concat(pages);
        Assert.Equal(4, Regex.Matches(text, "ModułRAM").Count);
        foreach (var number in Enumerable.Range(1, 4))
            Assert.Contains($"ModułRAM{number}", text);
        Assert.Equal(3, Regex.Matches(text, "Dyskwewnętrzny").Count);
        Assert.Contains("Ustalenie-30", text);
        Assert.Contains("Naczęści", text);
        Assert.Contains("WYCENANIEZATWIERDZONA", text);
        Assert.Contains("⚠", text);
    }

    [PostgreSqlFact]
    public async Task PdfDownloadRequiresLoginAndUsesRequestedOlderReport()
    {
        await Import(Sample);
        var study = Study();
        await Import(Changed(root =>
        {
            root["reportId"] = Guid.NewGuid();
            root["createdAtUtc"] = DateTimeOffset.UtcNow.AddYears(2);
            root["inventory"]!["device"]!["model"]!["value"] = "NEWER-MACHINE";
        }));
        await using var host = WebTests.CreateHost();
        using var client = WebTests.Client(host);
        string url = $"/Report/{study.Report.ReportId}?handler=Pdf";
        using var anonymous = await client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        var user = await AccountTests.LoginEmployee(host, client);
        var panel = WebUtility.HtmlDecode(await client.GetStringAsync($"/Report/{study.Report.ReportId}"));
        Assert.Contains("Strefa termiczna — ACPI", panel);
        Assert.Contains("Moduł RAM 1", panel);
        Assert.Contains("Sprawny", panel);
        using var response = await AccountTests.Post(client, url, new());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(study.FileName, response.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Contains("_Example-Model_", study.FileName);
        var body = string.Concat(Pages(await response.Content.ReadAsByteArrayAsync()));
        Assert.DoesNotContain("NEWER-MACHINE", body);
        Assert.Contains("DISK-SR", body);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(2, await db.Reports.CountAsync());
        Assert.True(await db.Audit.AnyAsync(a => a.Action == "DownloadPdf" && a.UserId == user.Id && a.ObjectId == study.Report.ReportId));
    }
}
