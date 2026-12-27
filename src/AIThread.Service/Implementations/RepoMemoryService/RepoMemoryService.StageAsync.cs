using AIThread.Common.Localization;
using AIThread.Service.Memory;
using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    // Simpan bukti di checkpoint lokal saja. Jangan membuat modul di katalog tim sebelum persetujuan.
    private async Task<Checkpoint> StageAsync(RepoProject project, Snapshot snapshot, Checkpoint state,
        IReadOnlyList<Observation> observations, int inspected, List<SourceFile> sources, WorkspaceScope scope, bool deep, CancellationToken ct)
    {
        var catalog = await modules.ListAsync(project.Key, includeMerged: true, ct);
        if (observations.Any(o => o.Findings.Any(f => f.FromTeam)) && (!secrets.Enabled || policies?.Get(project.Id).UseShared != true))
            throw DraftChanged;
        var prior = (state.Findings ?? []).Where(f => f.Module.Length > 0 && !f.Removal && f.State is "approve" or "reject")
            .ToDictionary(f => f.Id);
        var policy = PolicyHash(scope);
        var compatible = state.Ref == snapshot.Ref && state.EvidencePolicy == policy;
        var moved = prior.Values.Where(f => f.EvidenceKey != null).GroupBy(f => f.EvidenceKey!)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
        var paths = sources.Select(f => secrets.Redact(f.Path)).ToHashSet(StringComparer.Ordinal);
        var unique = observations.SelectMany(o => o.Findings).Where(f => f.EvidenceKey != null)
            .GroupBy(f => f.EvidenceKey!).Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet();
        var reused = 0;
        var findings = new Dictionary<Guid, RepoMemoryFindingState>();
        foreach (var group in observations.GroupBy(o => o.Module, StringComparer.OrdinalIgnoreCase))
        {
            var name = ModuleRegistry.Resolve(catalog, group.Key) ?? group.Key;
            foreach (var item in group.SelectMany(o => o.Findings))
            {
                if (findings.ContainsKey(item.Id)) continue;
                var finding = item with { Module = name, Commit = snapshot.Commit };
                if (compatible && (prior.TryGetValue(item.Id, out var previous)
                    || (item.EvidenceKey is { } key && unique.Contains(key) && moved.TryGetValue(key, out previous)
                        && !paths.Contains(previous.File))) && previous.Module == name)
                {
                    // Pertahankan koreksi manusia, tetapi ambil lokasi bukti dari commit saat ini.
                    finding = finding with { Text = previous.Text, State = previous.State, Reason = "unchanged", FromTeam = previous.FromTeam || finding.FromTeam };
                    reused++;
                }
                findings.Add(item.Id, finding);
            }
        }

        // Hanya usulkan penghapusan jika seluruh rujukan modul lama hilang dari daftar sumber, bukan karena model diam.
        if (deep && state.Ref == snapshot.Ref && prior.Count != 0)
        {
            var seen = findings.Values.Select(f => f.Module).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var group in prior.Values.Where(f => f.State == "approve").GroupBy(f => f.Module))
            {
                if (seen.Contains(group.Key) || group.Any(f => paths.Contains(f.File))) continue;
                var old = group.First();
                var text = Lang.T("Sumber lama tidak lagi tercakup. Hapus baseline modul dan tandai wiki sebagai tidak teramati?",
                    "Previous sources are no longer covered. Remove the module baseline and mark the wiki as unobserved?");
                var removal = old with { Id = Guid.NewGuid(), Text = text, Removal = true, State = "pending", Reason = "removal", Verified = false };
                findings.Add(removal.Id, removal);
            }
        }
        var team = findings.Values.Count(f => f.Reason == "team" && f.State == "approve");
        var unchanged = state.LastDeep == deep && reused == findings.Count && reused == prior.Count;
        var teamOnly = team > 0 && team == findings.Count && prior.Count == 0;
        if (!teamOnly)
        {
            // A mixed draft may replace a local baseline. A team grant alone cannot approve that write.
            foreach (var item in findings.Values.Where(f => f.Reason == "team" && f.State == "approve").ToArray())
                findings[item.Id] = item with { State = "pending" };
            team = 0;
        }
        return state with
        {
            Commit = snapshot.Commit, Ref = snapshot.Ref, ScannedAt = clock.GetUtcNow().UtcDateTime,
            Findings = findings.Values.ToArray(),
            LastDeep = deep, EvidencePolicy = policy, UnchangedCount = reused + team, TechnicalOnly = null,
            Sample = deep ? state.Sample : state.Sample! with { Complete = true },
            Draft = findings.Count == 0 || unchanged || teamOnly ? null : new Draft(Guid.NewGuid(), Lang.Current, inspected, sources.Count, deep, policy),
            Deep = deep ? state.Deep! with { Complete = true, Published = unchanged && findings.Values.Any(f => f.State == "approve") } : state.Deep
        };
    }
}
