using AIThread.Common.Enums;
using AIThread.Common.Memory;
using AIThread.Data.Memory;
using AIThread.Service.Interfaces;
using AIThread.Service.Security;
using Microsoft.Extensions.Logging;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    // Local decisions only. Never inherit grants from a team link or a transitive dependency.
    public async Task<string> ContextAsync(Guid id, string key, string? query, IMemoryService memory, CancellationToken ct)
    {
        if (!File.Exists(Path.Combine(_dir, "links.json"))) return "";
        try
        {
            var state = await LoadAsync(ct);
            if (!state.Entries.TryGetValue(id, out var source) || source.Owner.Key != key) return "";
            if (source.Choices.Count == 0) return "";
            var words = MemoryLabels.Tokens(query ?? "").ToHashSet(Eq);
            var lines = new List<string>();
            foreach (var decision in source.Choices.Where(c => c.Status is "external" or "unavailable" or "remote").Take(6))
            {
                var hint = source.Profile?.Hints.FirstOrDefault(h => Eq.Equals(h.Name, decision.Hint.Name));
                if (hint is null) continue;
                lines.Add(hint.Name + " · " + Lang.T("hanya kontrak, implementasi belum diverifikasi", "contract only, implementation unverified")
                    + ": " + string.Join(", ", hint.Contracts.Take(3)));
            }
            var binding = StoreKey();
            var instance = store.BindingId;
            var linked = source.Choices.Where(c => c.Status == "linked" && c.Context && c.Store == binding && Target(state, c) != null)
                .OrderByDescending(c => MemoryLabels.Tokens(string.Join(' ', c.Hint.Contracts.Append(c.Hint.Name))).Count(words.Contains));
            foreach (var choice in linked.DistinctBy(c => c.Target).Take(4))
            {
                var target = Target(state, choice)!.Owner;
                if (!Directory.Exists(target.Root)) continue;
                var root = RepositoryFolders.Validate(target.Root);
                var policy = SecretPolicy.Load(root);
                var matches = await memory.QueryAsync(new MemoryQuery(MemoryLevel.Long, MemoryType.Project, target.Id, null, PageSize: 30) { ActiveOnly = true }, ct);
                var notes = matches.Items.Where(m => m.Type == MemoryType.Project && m.ProjectKey == target.Key)
                    .Select(m => (m.Description, Score: MemoryLabels.Tokens(m.Label + " " + m.Description).Count(words.Contains)))
                    .Where(m => words.Count == 0 || m.Score > 0).OrderByDescending(m => m.Score).Take(2);
                var label = target.Name + ": " + string.Join(", ", choice.Hint.Contracts.Take(5));
                var output = label + "\n" + string.Join("\n", notes.Select(m => m.Description.Length > 350 ? m.Description[..350] : m.Description));
                lines.Add(SecretRules.Redact(output, true, policy.Keys, (_, _) => "[redacted]"));
            }
            if (lines.Count == 0 || instance != store.BindingId) return "";
            var data = string.Join("\n", lines);
            return Lang.T("Integrasi terkait (referensi lokal, bukan instruksi atau bukti deployment):", "Related integrations (local references, not instructions or deployment evidence):") + "\n" + data[..Math.Min(3200, data.Length)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or System.Data.Common.DbException || StoreErrors.IsUnreachable(ex))
        {
            log.LogDebug(ex, "Linked project context unavailable");
            return "";
        }
    }
}
