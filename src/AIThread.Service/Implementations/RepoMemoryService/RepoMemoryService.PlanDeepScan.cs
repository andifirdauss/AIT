using System.Security.Cryptography;
using System.Text.Json;
using AIThread.Service.Memory;
using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private static DeepProgress PlanDeepScan(Snapshot snapshot, List<SourceFile> sources, DeepProgress? prior, WorkspaceScope scope)
    {
        // Never reuse text produced under another masking policy, including a local policy change at the same HEAD.
        var policy = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope.Secrets)));
        if (prior is null || prior.Policy != policy)
            return new DeepProgress(snapshot, sources.Count, [], [], [], 0, policy, []);

        var current = sources.ToDictionary(f => f.Path, f => f.Blob, StringComparer.Ordinal);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, blob) in prior.Processed)
            if (!current.TryGetValue(path, out var next) || next != blob) changed.Add(path);
        // During a restart the unprocessed files were already accounted for when constructing this plan.
        if (prior.Snapshot == snapshot && changed.Count == 0 && prior.Eligible == sources.Count) return prior;
        foreach (var path in current.Keys)
            if (!prior.Processed.ContainsKey(path)) changed.Add(path);

        // A path can belong to several cited business modules. Walk the path/module links in both
        // directions, including inferred stems for newly added files and old paths for deletions.
        var byPath = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var byModule = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Link(string path, string module)
        {
            if (!byPath.TryGetValue(path, out var modules)) byPath[path] = modules = [];
            if (!byModule.TryGetValue(module, out var paths)) byModule[module] = paths = [];
            modules.Add(module);
            paths.Add(path);
        }
        foreach (var path in current.Keys.Union(changed, StringComparer.Ordinal))
            if (CodeMapHeuristics.ModuleStem(path) is { } stem) Link(path, stem);
        foreach (var observation in prior.Observations)
            foreach (var source in observation.Sources) Link(source.Path, observation.Module);

        var pending = new Queue<string>(changed);
        while (pending.TryDequeue(out var pendingPath))
        {
            if (!byPath.TryGetValue(pendingPath, out var names)) continue;
            foreach (var name in names)
                if (byModule.Remove(name, out var paths))
                    foreach (var linked in paths)
                        if (changed.Add(linked)) pending.Enqueue(linked);
        }
        var retained = prior.Observations.Where(o => byModule.ContainsKey(o.Module)).ToList();
        for (var i = 0; i < retained.Count; i++)
        {
            var item = retained[i];
            retained[i] = item with { Findings = item.Findings.Select(f => f with { Commit = snapshot.Commit }).ToArray() };
        }
        foreach (var path in changed) current.Remove(path);
        return new DeepProgress(snapshot, sources.Count, current, retained,
            prior.Skipped.Where(current.ContainsKey).ToHashSet(StringComparer.Ordinal), current.Count, policy,
            prior.Published && snapshot.Ref == prior.Snapshot.Ref
                ? retained.Select(o => o.Module).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : []);
    }
}
