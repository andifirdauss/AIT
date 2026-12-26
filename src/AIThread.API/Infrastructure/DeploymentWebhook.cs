using System.Runtime.InteropServices;
using System.Security.Cryptography;
using AIThread.Common.DTOs;
using Microsoft.AspNetCore.Http;

namespace AIThread.API.Infrastructure;

// Initialize before WebApplicationBuilder reads environment variables. Host restarts within the same process reuse
// the digest; child processes (CLI, build, planner commands) must not inherit the operator's deployment credential.
public sealed class DeploymentWebhook
{
    private const string Variable = "AIT_DEPLOYMENT_TOKEN";
    private static readonly Lazy<DeploymentWebhook> ProcessWebhook = new(() =>
    {
        var token = Environment.GetEnvironmentVariable(Variable);
        if (token is not null) Environment.SetEnvironmentVariable(Variable, null);
        return new DeploymentWebhook(token);
    });

    private readonly byte[]? _digest;

    public DeploymentWebhook(string? token)
    {
        if (token is { Length: >= 32 and <= 256 } && token.All(c => c is >= '!' and <= '~'))
            _digest = SHA256.HashData(MemoryMarshal.AsBytes(token.AsSpan()));
    }

    public static DeploymentWebhook Initialize() => ProcessWebhook.Value;

    public bool Enabled => _digest is not null;

    public bool Authorized(IHeaderDictionary headers)
    {
        var values = headers.Authorization;
        if (_digest is null || values.Count != 1 || values[0] is not { Length: >= 39 and <= 263 } header ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(MemoryMarshal.AsBytes(header.AsSpan(7)), digest);
        return CryptographicOperations.FixedTimeEquals(digest, _digest);
    }

    // Reject the operator token anywhere in a decoded payload, even embedded in an otherwise valid identifier.
    public static bool ContainsCredential(IHeaderDictionary headers, ReportDeploymentRequest request)
    {
        var token = headers.Authorization[0].AsSpan(7);
        return request.EventId.AsSpan().Contains(token, StringComparison.Ordinal) ||
               request.Commit.AsSpan().Contains(token, StringComparison.OrdinalIgnoreCase) ||
               request.Version.AsSpan().Contains(token, StringComparison.Ordinal) ||
               request.Source.AsSpan().Contains(token, StringComparison.Ordinal) ||
               request.Note.AsSpan().Contains(token, StringComparison.Ordinal) ||
               request.Environment.AsSpan().Contains(token, StringComparison.Ordinal) ||
               request.Ref.AsSpan().Contains(token, StringComparison.Ordinal);
    }
}
