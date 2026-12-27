using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIThread.Common.IO;
using AIThread.Common.Memory;
using AIThread.Service.Interfaces;
using AIThread.Service.Security;
using AIThread.Service.Workspace;

namespace AIThread.Service.Memory;

public sealed record TechnicalFact(string Text, string File, int Line);

// A replaceable index of the last scan, never a long-memory row or a shared knowledge artifact.
public static partial class TechnicalMemory
{
    private const int AnalyzerVersion = 1;
    private const int MaxFacts = 8_000;
    private sealed record Index(string Identity, TechnicalFact[] Facts, string? Scope = null, Dictionary<string, string>? Blobs = null);

    private static string IndexPath(Guid id, string? directory) =>
        Path.Combine(directory ?? Path.Combine(AppStorage.Root, "repo-memory"), "technical", $"{id:N}.json");

    // Neither credentials in a remote-derived key nor local absolute paths belong in the index.
    private static string Identity(Guid id, string key, WorkspaceScope scope, string branch, string commit) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            AnalyzerVersion, id, key, scope.Root, branch, commit, scope.Secrets
        })));

    public static void Replace(Guid projectId, string key, string root, string branch, string commit,
        IReadOnlyList<TechnicalFact> facts, string? stateDirectory = null, SecretPolicy? evidencePolicy = null,
        Dictionary<string, string>? blobs = null)
    {
        var path = IndexPath(projectId, stateDirectory);
        var scope = new WorkspaceScope(root);
        if (evidencePolicy != null && (!scope.Secrets.Keys.SequenceEqual(evidencePolicy.Keys)
            || !scope.Secrets.Deny.SequenceEqual(evidencePolicy.Deny) || !scope.Secrets.Allow.SequenceEqual(evidencePolicy.Allow)))
        {
            Remove(projectId, stateDirectory);
            return;
        }
        var accepted = facts.Where(f => SafeFact(f, scope)).Distinct().Take(MaxFacts).ToArray();
        if (accepted.Length == 0 || string.IsNullOrWhiteSpace(key))
        {
            Remove(projectId, stateDirectory);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = File.Create(temp))
                JsonSerializer.Serialize(output, new Index(Identity(projectId, key, scope, branch, commit), accepted,
                    Identity(projectId, key, scope, branch, ""), blobs));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    internal static async Task<Dictionary<string, (string Blob, TechnicalFact[] Facts)>> CachedAsync(Guid id, string key,
        WorkspaceScope scope, string branch, string directory, CancellationToken ct)
    {
        var path = IndexPath(id, directory);
        if (!File.Exists(path)) return [];
        try
        {
            await using var stream = File.OpenRead(path);
            if (stream.Length > 8 * 1024 * 1024) return [];
            var index = await JsonSerializer.DeserializeAsync<Index>(stream, cancellationToken: ct);
            if (index?.Blobs == null || index.Scope != Identity(id, key, scope, branch, "")
                || index.Facts is not { Length: <= MaxFacts }) return [];
            return index.Facts.Where(f => SafeFact(f, scope) && index.Blobs.ContainsKey(f.File))
                .GroupBy(f => f.File).ToDictionary(g => g.Key, g => (index.Blobs[g.Key], g.ToArray()));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    public static void Remove(Guid projectId, string? stateDirectory = null)
    {
        var path = IndexPath(projectId, stateDirectory);
        if (File.Exists(path)) File.Delete(path);
    }

    public static async Task<IReadOnlyList<TechnicalFact>> ReadAsync(Guid projectId, string key, string root,
        ILearningPolicyStore? policies, CancellationToken ct, string? stateDirectory = null)
    {
        var path = IndexPath(projectId, stateDirectory);
        if (string.IsNullOrWhiteSpace(key) || !File.Exists(path) || policies?.Get(projectId).Mode is not ("balanced" or "automatic")
            || !Directory.Exists(root)) return [];

        Index? index;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 8 * 1024 * 1024) return [];
            index = await JsonSerializer.DeserializeAsync<Index>(stream, cancellationToken: ct);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return []; }
        if (index?.Facts is not { Length: > 0 and <= MaxFacts }) return [];

        // A detached checkout resolves to HEAD. A failed Git read never authorizes a stale snapshot.
        Task<GitResult> Git(params string[] args) => GitProcess.RunAsync(root,
            ["--no-replace-objects", "rev-parse", "--verify", .. args], ct, timeout: TimeSpan.FromSeconds(5), localOnly: true);
        var branch = await Git("--symbolic-full-name", "HEAD");
        if (!branch.Ok) return [];
        var head = await Git("HEAD^{commit}");
        if (!head.Ok) return [];
        var scope = new WorkspaceScope(root);
        if (index.Identity != Identity(projectId, key, scope, branch.Output.Trim(), head.Output.Trim())
            || !index.Facts.All(f => SafeFact(f, scope))) return [];
        return index.Facts;
    }

    // Bounded, request-specific context. Never embed the live result in prepared Hub files or their cache.
    public static async Task<string> ContextAsync(Guid id, string key, string root, ILearningPolicyStore? policies,
        string? query, CancellationToken ct, string? stateDirectory = null)
    {
        var facts = await ReadAsync(id, key, root, policies, ct, stateDirectory);
        if (facts.Count == 0) return string.Empty;
        var terms = MemoryLabels.Tokens(query, 12);
        IEnumerable<TechnicalFact> selection = facts;
        if (!string.IsNullOrWhiteSpace(query))
        {
            if (terms.Count == 0) terms = [query.Trim()];
            selection = facts.Select(f => (Fact: f, Score: terms.Count(term =>
                    f.Text.Contains(term, StringComparison.OrdinalIgnoreCase) || f.File.Contains(term, StringComparison.OrdinalIgnoreCase))))
                .Where(x => x.Score > 0).OrderByDescending(x => x.Score).Select(x => x.Fact);
        }
        var result = new StringBuilder();
        foreach (var fact in selection.Take(12))
        {
            if (result.Length + fact.Text.Length + fact.File.Length + 16 > 2_400) break;
            result.Append("- ").Append(fact.File).Append(':').Append(fact.Line).Append(" · ").AppendLine(fact.Text);
        }
        return result.ToString();
    }
}
