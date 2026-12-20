using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent;

public partial class MainWindow
{
    private AgentClient? uploader;

    private void ConfigureUpload()
    {
        try
        {
            uploader = new AgentClient(AgentClient.ReadConfiguration(Path.Combine(AppContext.BaseDirectory, "serwer.json")));
            RefreshUpload();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            SendButton.ToolTip = ex is FileNotFoundException
                ? "Brak serwer.json w folderze programu. Możesz zapisać raport lokalnie."
                : "Sprawdź plik serwer.json. Pobierz konfigurację z panelu administracyjnego.";
        }
    }

    private void RefreshUpload()
    {
        if (uploader == null) return;
        SendButton.IsEnabled = session.CanSend;
        SendButton.ToolTip = session.CanSend ? "Wyślij zapisany raport przez HTTPS." : "Najpierw zapisz raport.";
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (uploader == null || !session.CanSend) return;
        using var cancellation = new CancellationTokenSource();
        saving = true;
        activeRead = cancellation;
        SendButton.IsEnabled = SaveReportButton.IsEnabled = ReadButton.IsEnabled = BenchmarkButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!uploader.HasSession)
                {
                    var dialog = new AgentLogin { Owner = this };
                    if (dialog.ShowDialog() != true)
                    {
                        ReadStatus.Text = "Anulowano logowanie. Raport pozostaje na nośniku.";
                        return;
                    }
                    ReadStatus.Text = "Logowanie do systemu…";
                    var login = uploader.LoginAsync(dialog.Login.Text, dialog.Pin.Password, cancellation.Token);
                    dialog.Pin.Clear();
                    var error = await login;
                    if (error != null)
                    {
                        ReadStatus.Text = error;
                        return;
                    }
                }
                ReadStatus.Text = "Wysyłanie raportu…";
                var result = await uploader.SendAsync(session, cancellation.Token);
                if (result == null) continue;
                ReadStatus.Text = DescribeUpload(result);
                return;
            }
            ReadStatus.Text = "Sesja odrzucona. Zaloguj się ponownie.";
        }
        catch (Exception ex)
        {
            ReadStatus.Text = ex switch
            {
                HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } =>
                    "Nie można potwierdzić certyfikatu serwera. Sprawdź odcisk, adres i ważność certyfikatu.",
                HttpRequestException { StatusCode: not null } => "Serwer jest niedostępny. Spróbuj ponownie.",
                HttpRequestException => "Brak połączenia. Sprawdź sieć lokalną, serwer i zaporę.",
                OperationCanceledException when cancellation.IsCancellationRequested => "Anulowano wysyłanie.",
                OperationCanceledException => "Serwer nie odpowiedział na czas. Możesz ponowić wysyłkę.",
                IOException or UnauthorizedAccessException or InvalidDataException => "Nie można zweryfikować zapisanego pliku.",
                _ => "Nie udało się potwierdzić przesłania. Sprawdź plik i połączenie z serwerem."
            };
        }
        finally
        {
            saving = false;
            activeRead = null;
            CancelButton.IsEnabled = false;
            ReadButton.IsEnabled = BenchmarkButton.IsEnabled = SaveReportButton.IsEnabled = true;
            RefreshUpload();
        }
    }

    private static string DescribeUpload(UploadResponse response) => response.Status switch
    {
        "Imported" => response.Device == "PendingReview" ? "Przesłano raport. Wymaga weryfikacji w panelu." : "Przesłano raport.",
        "AlreadyImported" => "Raport już znajduje się w systemie.",
        "Conflict" => "Konflikt. W systemie jest inna treść tego raportu. Wykonaj nowe badanie.",
        "Rejected" => $"Odrzucono raport. {response.Reason}",
        _ => "Nieznana odpowiedź serwera."
    };
}

internal sealed class AgentLogin : Window
{
    public TextBox Login { get; } = new() { MaxLength = 32, Padding = new Thickness(5) };
    public PasswordBox Pin { get; } = new() { MaxLength = 8, Padding = new Thickness(5) };

    public AgentLogin()
    {
        Title = "Logowanie do systemu";
        Width = 350;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new Label { Content = "Login", Target = Login });
        panel.Children.Add(Login);
        panel.Children.Add(new Label { Content = "PIN do agenta (6–8 cyfr)", Target = Pin });
        panel.Children.Add(Pin);
        var submit = new Button { Content = "Zaloguj i wyślij", IsDefault = true, IsEnabled = false, Padding = new Thickness(8) };
        void Validate() => submit.IsEnabled = Login.Text.Length >= 3 && Pin.Password.Length >= 6 && Pin.Password.All(char.IsAsciiDigit);
        Login.TextChanged += (_, _) => Validate();
        Pin.PasswordChanged += (_, _) => Validate();
        submit.Click += (_, _) => DialogResult = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(submit);
        buttons.Children.Add(new Button { Content = "Anuluj", IsCancel = true, Padding = new Thickness(8), Margin = new Thickness(8, 0, 0, 0) });
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => Login.Focus();
    }
}
