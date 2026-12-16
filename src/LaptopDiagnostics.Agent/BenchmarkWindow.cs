using System.Diagnostics;
using System.Windows;
using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Agent.Core.Benchmarks;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent;

public partial class MainWindow
{
    private IReadOnlyList<BenchmarkResult> lastBenchmarks = [];

    private void PrepareBenchmarks_Click(object sender, RoutedEventArgs e)
    {
        if (!ReleaseBuild()) return;
        var power = WindowsConditions.Power();
        PowerNotice.Text = DescribePower(power) + (power.ACLineStatus == 0
            ? "\nWyniki na baterii nie są porównywalne z wynikami przy zasilaczu" : "");
        Confirmation.Visibility = Visibility.Visible;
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
        var watch = Stopwatch.StartNew();
        var progress = new Progress<BenchmarkProgress>(phase =>
        {
            if (activeRead != cancellation || cancellation.IsCancellationRequested) return;
            BenchmarkBar.Value = phase.Percent;
            string step = phase.Step == 0 ? phase.Method == "RAM-INT" ? "przygotowanie" : "rozgrzewka"
                : phase.Method == "RAM-INT" ? $"wzorzec {phase.Step}/{phase.Total}" : $"próba {phase.Step}/{phase.Total}";
            ReadStatus.Text = $"{phase.Method} — {step}";
        });
        try
        {
            string version = typeof(MainWindow).Assembly.GetName().Version!.ToString();
            var suite = new BenchmarkSuite(version, new ThermalReader(new WmiCimSource()));
            lastBenchmarks = await suite.RunAsync(progress, cancellation.Token);
            watch.Stop();
            BenchmarkOutput.Text = string.Join("\n\n", lastBenchmarks.Select(DescribeResult)) +
                "\n\nTest obejmuje wyłącznie przydzielony bufor i NIE zastępuje MemTest86.";
            bool cancelled = lastBenchmarks.Any(r => r.Status == BenchmarkStatus.Cancelled);
            ReadStatus.Text = $"{(cancelled ? "Anulowano" : "Zakończono")} — {watch.Elapsed.TotalSeconds:F2} s";
            if (!cancelled) BenchmarkBar.Value = 100;
        }
        catch (Exception ex)
        {
            ReadStatus.Text = $"Błąd pomiaru: {ex.Message}";
        }
        finally
        {
            activeRead = null;
            BenchmarkButton.IsEnabled = ReadButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            BenchmarkBar.Visibility = Visibility.Collapsed;
        }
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
