using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace LaptopDiagnostics.Agent;

public partial class MainWindow
{
    private bool saving;

    private static bool IsNetwork(string directory)
    {
        if (directory.StartsWith(@"\\") || directory.StartsWith("//")) return true;
        try { return new DriveInfo(directory).DriveType == DriveType.Network; }
        catch (IOException) { return false; }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (saving) e.Cancel = true;
    }

    private async void SaveReport_Click(object sender, RoutedEventArgs e)
    {
        saving = true;
        SendButton.IsEnabled = false;
        SaveReportButton.IsEnabled = ReadButton.IsEnabled = BenchmarkButton.IsEnabled = false;
        try
        {
            bool existing = session.SavedPath != null;
            string? directory = network && !existing ? null : Path.Combine(AppContext.BaseDirectory, "Raporty");
            if (directory == null)
                MessageBox.Show(this, "Program działa z sieci. Wybierz lokalny folder na raport.", "Zapis raportu");

            while (true)
            {
                if (directory == null)
                {
                    var dialog = new OpenFolderDialog { Title = "Wybierz folder na raport JSON" };
                    if (dialog.ShowDialog(this) != true)
                    {
                        ReadStatus.Text = "Anulowano wybór folderu. Nie zapisano raportu.";
                        return;
                    }
                    directory = dialog.FolderName;
                }

                ReadStatus.Text = "Sprawdzanie raportu…";
                try
                {
                    string path = await Task.Run(() => session.Save(directory));
                    ReadStatus.Text = (existing ? "Raport już zapisany: " : "Zapisano i sprawdzono raport: ") + path;
                    return;
                }
                catch (Exception ex)
                {
                    ReadStatus.Text = (existing ? "Nie można potwierdzić istniejącego raportu. " :
                        "Nie udało się zapisać i zweryfikować raportu. ") + ex.Message;
                    if (existing || ex is not (IOException or UnauthorizedAccessException) ||
                        MessageBox.Show(this, ReadStatus.Text + "\nWybrać inny folder?", "Problem z zapisem",
                            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                    directory = null;
                }
            }
        }
        finally
        {
            saving = false;
            RefreshUpload();
            SaveReportButton.IsEnabled = ReadButton.IsEnabled = BenchmarkButton.IsEnabled = true;
        }
    }
}
