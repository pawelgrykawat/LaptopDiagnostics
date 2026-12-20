using System.Text.Json.Serialization;

namespace LaptopDiagnostics.Contracts;

public static class AgentApi
{
    public const string Prefix = "/api/agent/v1";
    public const string Session = Prefix + "/session";
    public const string Reports = Prefix + "/reports";
    public const int MaxBytes = 5 * 1024 * 1024;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AgentServer(string Address, string CertificateSha256);
public sealed class SessionRequest
{
    public required string Login { get; init; }
    public required string Pin { get; init; }
}

public sealed class SessionResponse
{
    public string? Token { get; init; }
    public DateTimeOffset? ExpiresUtc { get; init; }
    public string? Error { get; init; }
}

public sealed record UploadResponse(string Status, string? Reason, string? Device);
