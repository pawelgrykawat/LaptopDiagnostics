using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public sealed class AgentClient : IDisposable
{
    private readonly HttpClient http;
    private string? bearer;
    private DateTimeOffset expires;

    public bool HasSession => bearer != null && expires > DateTimeOffset.UtcNow;

    public static AgentServer ReadConfiguration(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 4096) throw new InvalidDataException();
        var config = JsonSerializer.Deserialize<AgentServer>(file, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            { AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false });
        if (config == null || !Uri.TryCreate(config.Address, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.Port <= 0 || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.PathAndQuery != "/" || uri.Fragment.Length > 0 || uri.IsLoopback
            || !IPAddress.TryParse(uri.Host, out var ip) || ip.GetAddressBytes() is not
                ([10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _])
            || config.CertificateSha256 is not { Length: 64 } || !config.CertificateSha256.All(char.IsAsciiHexDigit))
            throw new InvalidDataException();
        return config;
    }

    public static bool Matches(AgentServer server, X509Certificate2? certificate, SslPolicyErrors errors)
    {
        if (certificate == null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0 ||
            !string.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256),
                server.CertificateSha256, StringComparison.OrdinalIgnoreCase)) return false;
        // Only the pinned self-signed leaf may serve as the trust anchor for this connection.
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(certificate);
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        chain.ChainPolicy.DisableCertificateDownloads = true;
        return chain.Build(certificate);
    }

    public AgentClient(AgentServer server) : this(server, new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        ServerCertificateCustomValidationCallback = (_, cert, _, errors) => Matches(server, cert, errors)
    }) { }

    internal AgentClient(AgentServer server, HttpMessageHandler handler)
    {
        http = new HttpClient(handler)
        {
            BaseAddress = new Uri(server.Address), Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = 32768
        };
    }

    public async Task<string?> LoginAsync(string login, string pin, CancellationToken ct)
    {
        bearer = null;
        using var response = await http.PostAsJsonAsync(AgentApi.Session, new SessionRequest { Login = login, Pin = pin }, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests) return "Zbyt wiele prób. Spróbuj za minutę.";
        if ((int)response.StatusCode == 423) return "PIN zablokowany. Ustaw nowy PIN w profilu lub poproś administratora o reset.";
        if (response.StatusCode == HttpStatusCode.Unauthorized) return "Nieprawidłowy login lub PIN";
        response.EnsureSuccessStatusCode();
        var session = await response.Content.ReadFromJsonAsync<SessionResponse>(ct);
        if (session?.Token is not { Length: 64 } || !session.Token.All(char.IsAsciiHexDigit) ||
            session.ExpiresUtc is not { } end || end <= DateTimeOffset.UtcNow) throw new JsonException();
        bearer = session.Token;
        expires = end;
        return null;
    }

    public async Task<UploadResponse?> SendAsync(ReportSession session, CancellationToken ct)
    {
        if (!HasSession) return null;
        var bytes = await Task.Run(session.VerifiedBytes, ct);
        using var message = new HttpRequestMessage(HttpMethod.Post, AgentApi.Reports);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        message.Content = new ByteArrayContent(bytes);
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await http.SendAsync(message, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            bearer = null;
            return null;
        }
        if (response.StatusCode is not (HttpStatusCode.Conflict or HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge))
            response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<UploadResponse>(ct) ?? throw new JsonException();
    }

    public void Dispose()
    {
        bearer = null;
        http.Dispose();
    }
}
