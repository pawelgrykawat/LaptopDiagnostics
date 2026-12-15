using System.Windows;
using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent;

public partial class MainWindow : Window
{
    private readonly SystemIdentityReader identityReader = new(new WmiComputerSystemSource());
    private CancellationTokenSource? activeRead;

    public MainWindow()
    {
        InitializeComponent();
    }

    private async void ReadDevice_Click(object sender, RoutedEventArgs e)
    {
        using var cancellation = new CancellationTokenSource();
        activeRead = cancellation;
        ReadButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        ReadStatus.Text = "Odczyt w toku…";
        ManufacturerResult.Text = ModelResult.Text = SystemFamilyResult.Text = string.Empty;

        try
        {
            SystemIdentity identity = await identityReader.ReadAsync(cancellation.Token);
            ManufacturerResult.Text = FormatReading(identity.Manufacturer);
            ModelResult.Text = FormatReading(identity.Model);
            SystemFamilyResult.Text = FormatReading(identity.SystemFamily);
            ReadStatus.Text = string.Empty;
        }
        catch (OperationCanceledException)
        {
            ReadStatus.Text = "Anulowano odczyt.";
        }
        finally
        {
            activeRead = null;
            ReadButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }

    private void CancelRead_Click(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        ReadStatus.Text = "Anulowanie odczytu…";
        activeRead?.Cancel();
    }

    protected override void OnClosed(EventArgs e)
    {
        activeRead?.Cancel();
        base.OnClosed(e);
    }

    private static string FormatReading(HardwareReading<string> reading) => reading.Status switch
    {
        ReadingStatus.Ok => reading.Value!,
        ReadingStatus.Failed => $"Błąd odczytu: {reading.ErrorMessage}",
        ReadingStatus.NotAvailable when !string.IsNullOrWhiteSpace(reading.RawValue) =>
            $"Brak danych (surowa wartość: \"{reading.RawValue}\")",
        _ => "Brak danych"
    };
}
