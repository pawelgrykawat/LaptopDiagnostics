using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using LaptopDiagnostics.Agent.Core;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Tests;

public sealed partial class ReportTests
{
    private static readonly AgentServer Server = new("https://192.168.1.50:7443", new string('A', 64));

    [Theory]
    [InlineData("http://192.168.1.50")]
    [InlineData("https://localhost")]
    [InlineData("https://user@192.168.1.50")]
    [InlineData("https://192.168.1.50/path")]
    [InlineData("https://192.168.1.50?token=bad")]
    [InlineData("https://192.168.1.50:0")]
    [InlineData("https://1.1.1.1")]
    public void InvalidServerSettingsAreRejected(string address)
    {
        var path = Path.GetTempFileName();
        try
        {
            void Write(AgentServer config) => File.WriteAllText(path, JsonSerializer.Serialize(config, JsonSerializerOptions.Web));
            Write(Server with { Address = address });
            Assert.Throws<InvalidDataException>(() => AgentClient.ReadConfiguration(path));
            Write(Server with { CertificateSha256 = new string('X', 64) });
            Assert.Throws<InvalidDataException>(() => AgentClient.ReadConfiguration(path));
            Write(Server);
            Assert.Equal(Server, AgentClient.ReadConfiguration(path));
        }
        finally { File.Delete(path); }
    }

    private sealed class FakeServer(AgentServer server, X509Certificate2 certificate) : HttpMessageHandler
    {
        public int Logins { get; private set; }
        public List<byte[]> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!AgentClient.Matches(server, certificate, SslPolicyErrors.RemoteCertificateChainErrors))
                throw new HttpRequestException(HttpRequestError.SecureConnectionError, "TLS");
            if (request.RequestUri!.AbsolutePath == AgentApi.Session)
            {
                Logins++;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new SessionResponse
                    { Token = new string('B', 64), ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8) }) };
            }
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Bodies.Add(await request.Content!.ReadAsByteArrayAsync(ct));
            if (Bodies.Count == 1) throw new HttpRequestException("Lost response");
            if (Bodies.Count == 3) return new(HttpStatusCode.Unauthorized);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new UploadResponse("AlreadyImported", null, "Existing")) };
        }
    }

    [Fact]
    public async Task PinningAndRetryUseOnlyVerifiedFileAndMemorySession()
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=synthetic", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        var correct = Server with { CertificateSha256 = cert.GetCertHashString(HashAlgorithmName.SHA256) };
        Assert.False(AgentClient.Matches(correct, cert, SslPolicyErrors.RemoteCertificateNameMismatch));
        using var expired = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1));
        Assert.False(AgentClient.Matches(correct with { CertificateSha256 = expired.GetCertHashString(HashAlgorithmName.SHA256) },
            expired, SslPolicyErrors.RemoteCertificateChainErrors));
        using var wrong = new AgentClient(Server, new FakeServer(Server, cert));
        await Assert.ThrowsAsync<HttpRequestException>(() => wrong.LoginAsync("staff", "815362", default));
        var handler = new FakeServer(correct, cert);
        using var client = new AgentClient(correct, handler);
        var session = Session();
        Assert.False(session.CanSend);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = session.Save(dir.FullName);
            Assert.True(session.CanSend);
            byte[] original = File.ReadAllBytes(path);
            Assert.Null(await client.LoginAsync("staff", "815362", default));
            File.AppendAllText(path, " ");
            await Assert.ThrowsAsync<InvalidDataException>(() => client.SendAsync(session, default));
            Assert.Empty(handler.Bodies);
            File.WriteAllBytes(path, original);
            await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(session, default));
            Assert.Equal("AlreadyImported", (await client.SendAsync(session, default))!.Status);
            Assert.Equal(1, handler.Logins);
            Assert.All(handler.Bodies, bytes => Assert.Equal(original, bytes));
            Assert.Single(dir.GetFiles());
            Assert.Equal(original, File.ReadAllBytes(path));
            using var fresh = new AgentClient(correct, new FakeServer(correct, cert));
            Assert.False(fresh.HasSession);
            Assert.Null(await client.SendAsync(session, default));
            Assert.False(client.HasSession);
            session.BeginRead();
            Assert.False(session.CanSend);
        }
        finally { dir.Delete(true); }
    }
}
