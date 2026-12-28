using AIThread.Service.Models;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private async Task InvestigateAsync(AnalysisJob job, CancellationToken ct)
    {
        var inputs = new List<DiscoveryInput>();
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            if (!state.Entries.TryGetValue(job.Id, out var root) || !root.Preferences.Enabled) return;
            if (job.Rescan)
            {
                // Upgrade old profiles to line evidence. Unregistered candidates are never scanned here.
                var sources = Graph(state, job.Id).Select(x => x.Source).ToHashSet();
                foreach (var entry in state.Entries.Values)
                {
                    if (!sources.Contains(entry) && entry.Profile == null) continue;
                    if (!Directory.Exists(entry.Owner.Root)) continue;
                    if (!sources.Contains(entry) && entry.Profile?.Providers != null && job.Request == null) continue;
                    try { Scan(entry, ct); }
                    catch (InvalidOperationException) { entry.Dirty = true; }
                    catch (AppValidationException) { entry.Dirty = true; }
                }
                await SaveAsync(state, ct);
            }
            await BuildAsync(state, root, null, ct, inputs);
            inputs.RemoveAll(input => state.Entries[input.SourceId].Dirty || !Directory.Exists(state.Entries[input.SourceId].Owner.Root));
            var targeted = job.Request?.SourceId != null;
            inputs.RemoveAll(input =>
            {
                if (targeted) return input.SourceId != job.Request!.SourceId || !Eq.Equals(input.Hint.Name, job.Request.Name);
                var prior = root.Reviews.Find(r => r.Fingerprint == input.Fingerprint);
                // A rejection lasts for this evidence, unless the developer explicitly reopens this row.
                return prior != null && (job.Request == null || prior.Advice == null);
            });
        }
        finally { _gate.Release(); }

        if (inputs.Count == 0 && job.Request?.SourceId != null) throw Stale;
        if (inputs.Count == 0) return;
        if (advisor == null) throw new InvalidOperationException("Integration advisor unavailable");
        var answers = new List<Review>(inputs.Count);
        foreach (var input in inputs)
        {
            ct.ThrowIfCancellationRequested();
            if (job.Again && job.Request == null) break;
            var advice = await advisor.AnalyzeAsync(input, job.Request?.Note, ct);
            answers.Add(new(input.SourceId, input.Hint.Name, input.Fingerprint, advice));
        }

        // The model runs outside the state lock. A new decision, revocation or scan wins over an in-flight answer.
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            if (!state.Entries.TryGetValue(job.Id, out var root) || !root.Preferences.Enabled || _running.GetValueOrDefault(job.Id) != job) return;
            var live = new List<DiscoveryInput>();
            await BuildAsync(state, root, null, ct, live);
            var valid = live.Select(i => i.Fingerprint).ToHashSet();
            root.Reviews.RemoveAll(r => !valid.Contains(r.Fingerprint));
            foreach (var answer in answers)
            {
                if (!valid.Contains(answer.Fingerprint)) continue;
                if (job.Request?.SourceId == null && root.Reviews.Any(r => r.Fingerprint == answer.Fingerprint && r.Advice == null)) continue;
                root.Reviews.RemoveAll(r => r.Fingerprint == answer.Fingerprint);
                root.Reviews.Add(answer);
            }
            await SaveAsync(state, ct);
        }
        finally { _gate.Release(); }
    }
}
