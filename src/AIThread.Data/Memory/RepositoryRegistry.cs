using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Security;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Data.Memory;

public sealed class RepositoryRegistry(LongMemoryStore store)
{
    public const int MaxNameLength = 300;

    public async Task<TeamIntegration[]> ReadAsync(string sourceKey, CancellationToken ct)
    {
        if (!IsKey(sourceKey)) return [];
        await using var db = await store.CreateCatalogAsync(ct);
        var rows = db.RepositoryIntegrations.AsNoTracking().Where(x => x.SourceKey == sourceKey)
            .OrderBy(x => x.Name).AsAsyncEnumerable();
        var links = new List<TeamIntegration>();
        await foreach (var row in rows.WithCancellation(ct))
        {
            if (ReadLink(row) is { } link) links.Add(link);
        }
        return links.ToArray();
    }

    // Other installations write this catalog too. Never display untrusted URLs or raw registry JSON.
    internal static TeamIntegration? ReadLink(RepositoryIntegration row)
    {
        try
        {
            var link = new TeamIntegration(row.SourceKey, row.TargetKey, row.Name, row.Remote,
                JsonSerializer.Deserialize<string[]>(row.ContractsJson) ?? [],
                JsonSerializer.Deserialize<string[]>(row.ModulesJson) ?? [], row.Verification);
            return IsShareable(link) ? link : null;
        }
        catch (JsonException) { return null; }
    }

    public async Task SaveAsync(TeamIntegration link, CancellationToken ct)
    {
        if (!IsShareable(link))
            throw new InvalidOperationException(Lang.T(
                "Metadata integrasi tidak valid. Gunakan kunci bersama tanpa lokasi lokal atau kredensial.",
                "Invalid integration metadata. Use shared keys without local paths or credentials."));

        await using var db = await store.CreateCatalogAsync(ct);
        var row = await FindAsync(db, link.SourceKey, link.Name, ct);
        var contracts = JsonSerializer.Serialize(link.Contracts);
        var modules = JsonSerializer.Serialize(link.Modules);
        if (row is null)
        {
            row = new RepositoryIntegration { SourceKey = link.SourceKey, Name = link.Name };
            db.RepositoryIntegrations.Add(row);
        }
        else
        {
            if (row.TargetKey == link.TargetKey && row.Remote == link.Remote && row.ContractsJson == contracts
                && row.ModulesJson == modules && row.Verification == link.Verification) return;
            row.UpdatedAt = DateTime.UtcNow;
        }
        row.TargetKey = link.TargetKey;
        row.Remote = link.Remote;
        row.ContractsJson = contracts;
        row.ModulesJson = modules;
        row.Verification = link.Verification;
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveAsync(string sourceKey, string name, CancellationToken ct)
    {
        if (!IsKey(sourceKey)) return;
        await using var db = await store.CreateCatalogAsync(ct);
        var row = await FindAsync(db, sourceKey, name, ct);
        if (row is null) return;
        db.RepositoryIntegrations.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    private static Task<RepositoryIntegration?> FindAsync(IMemoryCatalogDb db, string sourceKey, string name, CancellationToken ct)
    {
        var normalized = name.ToLowerInvariant();
        return db.RepositoryIntegrations.SingleOrDefaultAsync(x => x.SourceKey == sourceKey && x.Name.ToLower() == normalized, ct);
    }

    private static bool IsShareable(TeamIntegration link) =>
        IsKey(link.SourceKey) && IsKey(link.TargetKey) && link.Name.Length <= MaxNameLength && IsIdentifier(link.Name)
        && link.Verification is "confirmed" or "matched"
        && (link.Remote is null || IsRemote(link.Remote))
        && link.Modules.All(IsIdentifier) && link.Contracts.All(IsContract);

    // Accept normalized git identities and namespaced manual keys, never local: IDs or filesystem paths.
    private static bool IsKey(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MemorySchema.ProjectKeyLength || value.StartsWith("local:", StringComparison.OrdinalIgnoreCase)) return false;
        var colon = value.IndexOf(':');
        return colon < 0 ? IsRepository(value)
            : colon > 1 && IsIdentifier(value[..colon]) && IsRepository(value[(colon + 1)..]) && NoSecrets(value);
    }

    private static bool IsRepository(string value) => !string.IsNullOrWhiteSpace(value)
        && !value.StartsWith('/') && !value.StartsWith('.') && !value.Contains("..", StringComparison.Ordinal)
        && value.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or '+') && NoSecrets(value);

    private static bool IsIdentifier(string value) => !string.IsNullOrWhiteSpace(value)
        && !value.Contains('/') && IsRepository(value);

    private static bool IsContract(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var separator = value.IndexOf(' ');
        if (separator < 0) return IsIdentifier(value);
        var prefix = value[..separator];
        var payload = value[(separator + 1)..];
        if (prefix is "grpc" or "topic") return IsIdentifier(payload);
        return prefix is "GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD" or "OPTIONS"
            && payload.StartsWith('/') && !payload.StartsWith("//", StringComparison.Ordinal)
            && !payload.Contains("..", StringComparison.Ordinal)
            && payload.All(c => char.IsLetterOrDigit(c) || c is '/' or '-' or '_' or '.' or '{' or '}' or ':' or '*')
            && NoSecrets(payload);
    }

    private static bool IsRemote(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.HostNameType == UriHostNameType.Dns && !uri.IsLoopback
        && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
        && uri.AbsoluteUri == value && IsRepository(uri.AbsolutePath[1..]) && NoSecrets(value);

    private static bool NoSecrets(string value) => SecretRules.Redact(value, true, null, static (_, _) => "") == value;
}
