using LaptopDiagnostics.Contracts;
using System.Windows;
using LaptopDiagnostics.Agent.Core;
using System.Security.Principal;

namespace LaptopDiagnostics.Agent;

public partial class MainWindow : Window
{
    private CancellationTokenSource? activeRead;
    private readonly ReportSession session;
    private readonly bool network;
    private static string AgentVersion => typeof(MainWindow).Assembly.GetName().Version!.ToString(3);

    public MainWindow()
    {
        InitializeComponent();
        using var identity = WindowsIdentity.GetCurrent();
        bool admin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        Privileges.Text = admin ? "Administrator: tak" : "Administrator: nie";
        network = IsNetwork(AppContext.BaseDirectory);
        session = new(new(AgentVersion, Environment.Version.ToString(),
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString()), admin, network);
        ConfigureUpload();
    }

    private async void ReadDevice_Click(object sender, RoutedEventArgs e)
    {
        using var cancellation = new CancellationTokenSource();
        activeRead = cancellation;
        session.BeginRead();
        RefreshUpload();
        SaveReportButton.IsEnabled = false;
        ReadButton.IsEnabled = false;
        BenchmarkButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        ReadStatus.Text = "Odczyt w toku…";
        ManufacturerResult.Text = ModelResult.Text = SystemFamilyResult.Text = string.Empty;
        SerialResult.Text = UuidResult.Text = WindowsResult.Text = ProcessorsResult.Text = MemoryResult.Text = string.Empty;
        GraphicsResult.Text = DisksResult.Text = string.Empty;
        BatteryResult.Text = HealthResult.Text = ThermalResult.Text = AccessNotice.Text = string.Empty;
        var report = new ReportFormatter();
        var source = new WmiCimSource();

        try
        {
            DeviceInventory inventory = await new DeviceInventoryReader(source).ReadAsync(cancellation.Token);
            ManufacturerResult.Text = report.Format(inventory.Device.Manufacturer);
            ModelResult.Text = report.Format(inventory.Device.Model);
            SystemFamilyResult.Text = report.Format(inventory.Device.SystemFamily);
            SerialResult.Text = $"Numer seryjny: {report.Format(inventory.Identifiers.SerialNumber)}";
            UuidResult.Text = $"UUID SMBIOS: {report.Format(inventory.Identifiers.SmbiosUuid)}";
            WindowsResult.Text = report.Lines(
                $"Nazwa: {report.Format(inventory.Windows.Caption)}",
                $"Wersja: {report.Format(inventory.Windows.Version)}",
                $"Kompilacja: {report.Format(inventory.Windows.BuildNumber)}",
                $"Architektura: {report.Format(inventory.Windows.OSArchitecture)}");
            ProcessorsResult.Text = report.FormatProcessors(inventory.Processors);
            MemoryResult.Text = report.FormatMemory(inventory.Memory);
            GraphicsResult.Text = report.FormatGraphics(inventory.Graphics);
            DisksResult.Text = report.FormatDisks(inventory.Disks);
            var battery = await new BatteryReader(source).ReadAsync(cancellation.Token);
            BatteryResult.Text = report.Batteries(battery);
            var reader = new DiskHealthReader(new WindowsNvmeSource(), source);
            var results = new List<DiskHealth>();
            foreach (var disk in inventory.Disks.Disks.Items)
                results.Add(await reader.ReadAsync(disk, cancellation.Token));
            HealthResult.Text = report.Disks(results);
            var progress = new Progress<int>(sample =>
            {
                if (activeRead == cancellation && !cancellation.IsCancellationRequested)
                    ReadStatus.Text = $"Strefy termiczne ACPI — próbka {sample}/3";
            });
            var temperatures = await new ThermalReader(source).ReadAsync(progress, cancellation.Token);
            ThermalResult.Text = report.Temperatures(temperatures);
            session.SetDevice(inventory, new(battery, results, temperatures));
            SaveReportButton.IsEnabled = true;
            ReadStatus.Text = "Odczyt zakończony.";
        }
        catch (OperationCanceledException)
        {
            ReadStatus.Text = "Anulowano odczyt.";
        }
        finally
        {
            if (report.HasDenial || source.AccessDenied)
                AccessNotice.Text = "Ograniczony dostęp do diagnostyki. Część parametrów wymaga uprawnień administratora. " +
                    "Pozostałe wyniki są dostępne. Możesz ponownie uruchomić aplikację jako administrator, aby rozszerzyć zakres diagnostyki.";
            activeRead = null;
            ReadButton.IsEnabled = true;
            BenchmarkButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }

    private void CancelRead_Click(object sender, RoutedEventArgs e)
    {
        if (Confirmation.IsVisible)
        {
            Confirmation.Visibility = Visibility.Collapsed;
            SaveReportButton.IsEnabled = session.CanSave;
            RefreshUpload();
            ReadButton.IsEnabled = BenchmarkButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            return;
        }
        CancelButton.IsEnabled = false;
        ReadStatus.Text = "Anulowanie operacji…";
        activeRead?.Cancel();
    }

    protected override void OnClosed(EventArgs e)
    {
        activeRead?.Cancel();
        uploader?.Dispose();
        base.OnClosed(e);
    }
}
