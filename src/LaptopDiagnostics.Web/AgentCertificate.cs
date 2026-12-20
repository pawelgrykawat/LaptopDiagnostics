using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using LaptopDiagnostics.Contracts;
using Microsoft.Extensions.Configuration.UserSecrets;
using System.Reflection;

namespace LaptopDiagnostics.Web;

public sealed class AgentCertificate
{
    public AgentServer? Server { get; private init; }

    public static AgentCertificate Configure(WebApplicationBuilder builder, IConfiguration secrets)
    {
        if (secrets["AgentLan:Address"] is not string address) return new();
        var uri = new Uri(address);
        if (uri.Scheme != "https" || !IPAddress.TryParse(uri.Host, out var ip) || !PrivateAddress(ip))
            throw new InvalidOperationException("Wymagany adres HTTPS w sieci lokalnej.");
        if (!System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Any(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(ip))))
        {
            Console.Error.WriteLine("Adres LAN niedostępny. Sprawdź konfigurację certyfikatu agenta.");
            return new();
        }
        var certificate = X509CertificateLoader.LoadPkcs12FromFile(secrets["AgentLan:Path"]!,
            // Schannel needs a user key container to serve TLS on Windows.
            secrets["AgentLan:Password"], X509KeyStorageFlags.UserKeySet);
        builder.WebHost.ConfigureKestrel(server =>
        {
            if (!builder.Environment.IsEnvironment("Testing"))
                server.ListenLocalhost(7243, listen => listen.UseHttps());
            server.Listen(ip, uri.Port, listen => listen.UseHttps(certificate));
        });
        return new() { Server = new(uri.GetLeftPart(UriPartial.Authority),
            certificate.GetCertHashString(HashAlgorithmName.SHA256)) };
    }

    private static bool PrivateAddress(IPAddress address) => address.GetAddressBytes() is
        [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];

    public static X509Certificate2 Create(IEnumerable<IPAddress> addresses)
    {
        using var key = RSA.Create(3072);
        var request = new CertificateRequest($"CN={Environment.MachineName}", key,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(Environment.MachineName);
        names.AddDnsName("localhost");
        foreach (var ip in addresses) names.AddIpAddress(ip);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature |
            X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(2));
    }

    public static async Task<int> RunAsync(string[] args)
    {
        if (Console.IsInputRedirected || args is not ["create-certificate", "--port", var portText, "--ip", .. var hosts]
            || hosts.Length == 0 || !int.TryParse(portText, out int port) || port is < 1024 or > 65535 or 7243 ||
            !hosts.All(s => IPAddress.TryParse(s, out var ip) && PrivateAddress(ip)))
        {
            Console.Error.WriteLine("Użyj interaktywnego terminala. create-certificate --port 7443 --ip 192.168.1.10 [kolejny adres IP]");
            return 1;
        }
        var addresses = hosts.Select(IPAddress.Parse).Distinct().ToArray();
        string password = AdminCommand.ReadHidden("Hasło PFX (minimum 12 znaków): ");
        if (password.Length < 12 || password != AdminCommand.ReadHidden("Powtórz hasło PFX: "))
        {
            Console.Error.WriteLine("Sprawdź długość i zgodność haseł.");
            return 1;
        }
        using var certificate = Create(addresses);
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LaptopDiagnostics", "Certificates");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"{Guid.NewGuid():N}.pfx");
        string address = $"https://{addresses[0]}:{port}";
        var settings = new Dictionary<string, string>
        {
            ["AgentLan:Path"] = path, ["AgentLan:Password"] = password, ["AgentLan:Address"] = address
        };
        var id = typeof(Program).Assembly.GetCustomAttribute<UserSecretsIdAttribute>()!.UserSecretsId;
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { "user-secrets", "set", "--id", id },
            RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false),
            UseShellExecute = false, CreateNoWindow = true
        };
        await File.WriteAllBytesAsync(path, certificate.Export(X509ContentType.Pfx, password));
        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(settings));
        process.StandardInput.Close();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) return 1;
        Console.WriteLine($"Zapisano certyfikat w {path}. Adres agenta {address}. Uruchom ponownie panel.");
        return 0;
    }
}
