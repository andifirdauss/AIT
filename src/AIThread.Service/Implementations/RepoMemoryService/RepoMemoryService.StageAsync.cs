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
        var prior = (state.Findings ?? []).Where(f => f.Module.Length > 0 && !f.Removal && f.State is "approve" or "reject")
            .ToDictionary(f => f.Id);
        var findings = new Dictionary<Guid, RepoMemoryFindingState>();
        foreach (var group in observations.GroupBy(o => o.Module, StringComparer.OrdinalIgnoreCase))
        {
            var name = ModuleRegistry.Resolve(catalog, group.Key) ?? group.Key;
            foreach (var item in group.SelectMany(o => o.Findings))
            {
                var finding = prior.TryGetValue(item.Id, out var previous) && previous.Module == name && state.Ref == snapshot.Ref
                    ? previous : item;
                findings.TryAdd(item.Id, finding with { Module = name, Commit = snapshot.Commit });
            }
        }

        // Hanya usulkan penghapusan jika seluruh rujukan modul lama hilang dari daftar sumber, bukan karena model diam.
        if (deep && state.Ref == snapshot.Ref && prior.Count != 0)
        {
            var paths = sources.Select(f => secrets.Redact(f.Path)).ToHashSet(StringComparer.Ordinal);
            var seen = findings.Values.Select(f => f.Module).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var group in prior.Values.Where(f => f.State == "approve").GroupBy(f => f.Module))
            {
                if (seen.Contains(group.Key) || group.Any(f => paths.Contains(f.File))) continue;
                var old = group.First();
                var text = Lang.T("Sumber lama tidak lagi tercakup. Hapus baseline modul dan tandai wiki sebagai tidak teramati?",
                    "Previous sources are no longer covered. Remove the module baseline and mark the wiki as unobserved?");
                var removal = old with { Id = Guid.NewGuid(), Text = text, Removal = true, State = "pending" };
                findings.Add(removal.Id, removal);
            }
        }
        return state with
        {
            Commit = snapshot.Commit, Ref = snapshot.Ref, ScannedAt = clock.GetUtcNow().UtcDateTime,
            Findings = findings.Values.ToArray(),
            Quick = null,
            Draft = findings.Count == 0 ? null : new Draft(Guid.NewGuid(), Lang.Current, inspected, sources.Count, deep, PolicyHash(scope)),
            Deep = deep ? state.Deep! with { Complete = true, Published = false } : state.Deep
        };
    }
}
