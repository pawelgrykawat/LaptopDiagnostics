using System.Diagnostics;
using System.Windows;
using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Agent.Core.Benchmarks;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent;

public partial class MainWindow
{
    private IReadOnlyList<BenchmarkResult> lastBenchmarks = [];
    private string confirmedVolume = "";

    private void PrepareBenchmarks_Click(object sender, RoutedEventArgs e)
    {
        if (!ReleaseBuild()) return;
        confirmedVolume = DiskBenchmark.TempVolume;
        DiskNotice.Text = confirmedVolume.Length == 0 ? "Test dysku pominięty — brak lokalnej litery TEMP"
            : $"Test zapisze tymczasowy plik 1 GiB na dysku {confirmedVolume} i usunie go po zakończeniu.";
        var power = WindowsConditions.Power();
        PowerNotice.Text = DescribePower(power) + (power.ACLineStatus == 0
            ? "\nWyniki na baterii nie są porównywalne z wynikami przy zasilaczu" : "");
        Confirmation.Visibility = Visibility.Visible;
        SaveReportButton.IsEnabled = false;
        SendButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        ReadButton.IsEnabled = BenchmarkButton.IsEnabled = false;
    }

    private static bool ReleaseBuild()
    {
#if DEBUG
        MessageBox.Show("Testy wydajności są dostępne w kompilacji Release.");
        return false;
#else
        return true;
#endif
    }

    private async void StartBenchmarks_Click(object sender, RoutedEventArgs e)
    {
        using var cancellation = new CancellationTokenSource();
        activeRead = cancellation;
        Confirmation.Visibility = Visibility.Collapsed;
        BenchmarkBar.Visibility = Visibility.Visible;
        BenchmarkBar.Value = 0;
        BenchmarkOutput.Text = "";
        lastBenchmarks = [];
        var watch = Stopwatch.StartNew();
        bool includeDisk = IncludeDisk.IsChecked == true;
        var progress = new Progress<BenchmarkProgress>(phase =>
        {
            if (activeRead != cancellation || cancellation.IsCancellationRequested) return;
            bool disk = phase.Method.StartsWith("DISK-");
            BenchmarkBar.Value = includeDisk && !disk ? phase.Percent * 0.75 : phase.Percent;
            if (disk)
            {
                ReadStatus.Text = phase.IsVerification ? "DISK-SR — weryfikacja danych poza pomiarem"
                    : phase.Step == 0 ? "DISK-SW — sprawdzanie celu i przygotowanie pliku"
                    : $"{phase.Method} — przejście {phase.Step}/{phase.Total}";
                return;
            }
            string step = phase.Step == 0 ? phase.Method == "RAM-INT" ? "przygotowanie" : "rozgrzewka"
                : phase.Method == "RAM-INT" ? $"wzorzec {phase.Step}/{phase.Total}" : $"próba {phase.Step}/{phase.Total}";
            ReadStatus.Text = $"{phase.Method} — {step}";
        });
        try
        {
            string version = AgentVersion;
            var suite = new BenchmarkSuite(version, new ThermalReader(new WmiCimSource()));
            lastBenchmarks = await suite.RunAsync(progress, cancellation.Token);
            var disks = await DiskBenchmark.RunAsync(version, includeDisk, confirmedVolume, progress, cancellation.Token);
            lastBenchmarks = [.. lastBenchmarks, .. disks];
            session.SetBenchmarks(new(BenchmarkRunStatus.Recorded, lastBenchmarks));
            watch.Stop();
            BenchmarkOutput.Text = string.Join("\n\n", lastBenchmarks.TakeWhile(r => r.Context.Disk == null).Select(DescribeResult)) +
                "\n\nTest obejmuje wyłącznie przydzielony bufor i NIE zastępuje MemTest86.\n\n" + DescribeDisk(disks);
            if (disks[0].Context.Disk?.Cleanup == DiskCleanup.Failed)
                AccessNotice.Text = "⚠ Nie udało się potwierdzić usunięcia pliku lub katalogu %TEMP%\\LaptopDiagnostics.";
            bool cancelled = lastBenchmarks.Any(r => r.Status == BenchmarkStatus.Cancelled);
            ReadStatus.Text = $"{(cancelled ? "Anulowano" : "Zakończono")} — {watch.Elapsed.TotalSeconds:F2} s";
            if (!cancelled) BenchmarkBar.Value = 100;
        }
        catch (Exception ex)
        {
            session.SetBenchmarks(new(BenchmarkRunStatus.Failed, lastBenchmarks));
            ReadStatus.Text = $"Błąd pomiaru: {ex.Message}";
        }
        finally
        {
            activeRead = null;
            SaveReportButton.IsEnabled = session.CanSave;
            RefreshUpload();
            BenchmarkButton.IsEnabled = ReadButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            BenchmarkBar.Visibility = Visibility.Collapsed;
        }
    }

    private static string DescribeDisk(BenchmarkResult[] results)
    {
        var disk = results[0].Context.Disk!;
        string bus = disk.BusType is int code ? HardwareLabels.DiskBus(code) : "brak danych";
        string media = disk.MediaType is int type ? HardwareLabels.DiskMedia(type) : "brak danych";
        var lines = new List<string>
        {
            $"Dysk {disk.Volume} {disk.Model} · {bus} · {media} · czas fazy {disk.PhaseDuration.TotalSeconds:F2} s"
        };
        if (disk.FreeBytes is long free) lines.Add($"Wolne przed testem: {free / 1073741824d:F2} GiB");
        if (disk.TemperatureBefore.HasValue || disk.TemperatureAfter.HasValue)
            lines.Add($"NVMe przed / po: {disk.TemperatureBefore?.ToString("F2") ?? "—"} / {disk.TemperatureAfter?.ToString("F2") ?? "—"} °C");
        foreach (var result in results)
        {
            string detail = result.Reason switch
            {
                BenchmarkReason.Disabled => "wyłączono w oknie",
                BenchmarkReason.UnsafeVolume => "niepewny wolumin TEMP",
                BenchmarkReason.UnknownDisk => "nie ustalono dysku lub magistrali",
                BenchmarkReason.UnsupportedBus => "niedozwolona magistrala",
                BenchmarkReason.InsufficientSpace => "potrzeba co najmniej 6 GiB wolnego miejsca",
                BenchmarkReason.InvalidSector => "nie ustalono zgodnego rozmiaru sektora",
                BenchmarkReason.TimeLimit => "przekroczono limit 120 s",
                BenchmarkReason.IncompleteWrite => "nie ukończono zapisu",
                BenchmarkReason.TooFewValidTrials => "za mało poprawnych przejść",
                BenchmarkReason.DataMismatch => "niezgodność danych w przejściu weryfikacyjnym",
                BenchmarkReason.AccessDenied => "odmowa dostępu",
                _ => "błąd wykonania"
            };
            string summary = result.Status switch
            {
                BenchmarkStatus.Completed => $"mediana {result.Median:F2} MB/s · rozrzut {result.RelativeSpread:P2}",
                BenchmarkStatus.Cancelled => "anulowano",
                BenchmarkStatus.Skipped => "pominięto — " + detail,
                _ => "przerwano — " + detail
            };
            lines.Add($"{result.MethodId} v{result.MethodVersion} · {summary} · poprawne {result.ValidTrials}/{result.Trials.Count}");
            if (result.Context.Disk?.MismatchedBlocks is int mismatches)
                lines.Add($"Bloki niezgodne ze wzorcem: {mismatches}");
        }
        lines.Add(disk.Cleanup switch
        {
            DiskCleanup.Removed => "Potwierdzono usunięcie pliku testowego.",
            DiskCleanup.Failed => "⚠ Nieudane sprzątanie pliku lub katalogu testowego.",
            _ => "Plik testowy nie powstał."
        });
        lines.Add("Wynik opisuje szybkość chwilową (plik 1 GiB mieści się w pamięci podręcznej SLC wielu SSD), nie ciągłą.");
        return string.Join("\n", lines);
    }

    private static string DescribePower(PowerSnapshot power)
    {
        string supply = power.ACLineStatus switch { 0 => "bateria", 1 => "sieć", _ => "brak danych o zasilaniu" };
        string saver = power.BatterySaver switch { true => "włączone", false => "wyłączone", _ => "brak danych" };
        string mode = power.EffectiveOverlayScheme is Guid overlay ? PowerOverlay.Classify(overlay) switch
        {
            PowerMode.BestEfficiency => "Najlepsza efektywność energetyczna",
            PowerMode.Balanced => "Zrównoważony",
            PowerMode.BestPerformance => "Najlepsza wydajność",
            _ => overlay.ToString("D")
        } : "brak danych";
        return $"{supply} · plan: {power.PlanName ?? "brak danych"} · tryb Windows: {mode} · oszczędzanie: {saver}";
    }

    private static string DescribeResult(BenchmarkResult result)
    {
        var ctx = result.Context;
        string header = $"{result.MethodId} v{result.MethodVersion} · wątki: {ctx.Threads}";
        if (ctx.BufferBytes > 0) header += $" · {ctx.BufferBytes / 1048576d:0.##} MiB";
        string value = result.Status switch
        {
            BenchmarkStatus.Cancelled => "Anulowano",
            BenchmarkStatus.Skipped => "Pominięto — za mało dostępnej pamięci",
            BenchmarkStatus.Failed => result.Reason switch
            {
                BenchmarkReason.TooFewValidTrials => "Za mało poprawnych prób",
                BenchmarkReason.ChecksumMismatch => "Błąd sumy kontrolnej w rozgrzewce",
                BenchmarkReason.AllocationFailure => "Błąd alokacji pamięci",
                _ => "Błąd wykonania"
            },
            _ when result.Checks != null =>
                $"Sprawdzono {result.Checks.Sum(c => c.CheckedBytes)} B · niezgodności: {result.Checks.Sum(c => c.Mismatches)}",
            _ => $"Mediana: {result.Median:F2} {(result.Unit == "units/s" ? "jedn./s" : result.Unit)} · rozrzut: {result.RelativeSpread * 100:F2}%"
        };
        if (result.Trials.Count > 0)
            value += $" · poprawne: {result.ValidTrials}/{result.Trials.Count}";
        if (result.Trials.Any(t => !t.Valid)) value += " · odrzucono próby z błędem sumy kontrolnej";
        if (result.Warmup is { } t)
            value += $"\nJednostka: {t.TotalMs:F2} ms · liczby całkowite {t.IntegerMs:F2} ms ({t.IntegerShare:P2})" +
                $" · Mandelbrot {t.MandelbrotMs:F2} ms ({t.MandelbrotShare:P2}) · sortowanie {t.SortMs:F2} ms ({t.SortShare:P2})";
        if (result.Checks is { Count: > 0 } checks)
            value += "\n" + string.Join(" · ", checks.Select(c => $"{PatternLabel(c.Pattern)}: {c.Mismatches}"));
        return $"{header}\n{value}\n{DescribePower(ctx.Power)}";
    }

    private static string PatternLabel(MemoryPattern pattern) => pattern switch
    {
        MemoryPattern.Zero => "00", MemoryPattern.Ones => "FF",
        MemoryPattern.Alternating => "AA/55", _ => "indeks XOR ziarno"
    };
}
