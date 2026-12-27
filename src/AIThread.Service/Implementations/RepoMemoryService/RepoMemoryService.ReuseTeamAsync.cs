using System.Security.Cryptography;
using System.Text;
using AIThread.Service.Memory;
using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private async Task ReuseTeamAsync(RepoProject project, WorkspaceScope scope, DeepProgress progress,
        IReadOnlyList<SourceFile> files, bool deep, CancellationToken ct)
    {
        if (shared == null || !secrets.Enabled || policies?.Get(project.Id) is not { UseShared: true } permissions
            || progress.Partial != null || progress.Complete || progress.Processed.Count == files.Count) return;
        if (progress.Policy != PolicyHash(scope)) throw DraftChanged;
        var head = progress.Snapshot;
        var team = await shared.ReadAsync(project.Key, head.Ref, head.Commit, progress.Policy,
            deep ? SharedAnalyzer + ":deep" : SharedAnalyzer + ":quick", ct);
        if (team.Count == 0) return;
        var paths = files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var changed = team.Where(f => !paths.TryGetValue(f.File, out var source) || f.Blob != source.Blob)
            .Select(f => f.Module).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (team[0].Commit != head.Commit)
        {
            // A newly added sibling can invalidate an older module even if its cited file did not change.
            var covered = team.Select(f => f.File).ToHashSet(StringComparer.Ordinal);
            foreach (var file in files)
                if (!covered.Contains(file.Path) && CodeMapHeuristics.ModuleStem(file.Path) is { } stem) changed.Add(stem);
        }
        foreach (var group in team.GroupBy(f => f.File, StringComparer.Ordinal))
        {
            if (!paths.TryGetValue(group.Key, out var file) || progress.Processed.ContainsKey(file.Path)
                || group.Any(f => changed.Contains(f.Module) || f.Blob != file.Blob)) continue;
            var evidence = await ReadEvidenceAsync(project.RootPath, [file], scope, ct, deep);
            var observations = new List<Observation>();
            foreach (var fact in group)
            {
                var excerpt = evidence.FirstOrDefault(e => e.FirstLine <= fact.Line && fact.Line <= e.LastLine);
                if (excerpt == null || string.IsNullOrWhiteSpace(excerpt.Text.Split('\n')[fact.Line - excerpt.FirstLine])) break;
                var key = EvidenceKey(excerpt, fact.Module, fact.Text, fact.Line);
                var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{key}\n{file.Path}"))[..16]);
                // Team consent saves analysis calls, never authorizes automatic publication of business rules.
                var review = permissions.Mode is "manual" or "observe" || TechnicalMemory.IsSensitive(fact.Text)
                    || TechnicalMemory.IsSensitive(fact.Module) || TechnicalMemory.IsSensitive(file.Path)
                    || TechnicalMemory.IsSensitive(excerpt.Text) || fact.Branch != head.Ref || fact.Commit != head.Commit;
                var finding = new RepoMemoryFindingState(id, fact.Text, file.Path, fact.Line, head.Commit, "team", "unknown",
                    review ? "pending" : "approve", fact.Module, EvidenceKey: key, Reason: "team", FromTeam: true);
                observations.Add(new Observation(fact.Module, [file], [finding]));
            }
            if (observations.Count != group.Count()) continue;
            if (policies.Get(project.Id) != permissions) throw DraftChanged;
            progress.Observations.AddRange(observations);
            progress.Processed.Add(file.Path, file.Blob);
            progress.Reused++;
        }
    }
}
