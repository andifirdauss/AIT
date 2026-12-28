using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    // Only links to registered projects. No registration, cloning, sharing or context permission in a batch.
    public async Task<DiscoveryReport> ConfirmAsync(Guid id, DiscoveryReview review, IProjectService projects, CancellationToken ct)
    {
        if (!review.Confirm || review.Selections is not { Length: > 0 and <= 1024 } || review.Selections.Any(s => s == null) ||
            review.Selections.DistinctBy(x => (x.SourceId, x.Name?.ToUpperInvariant())).Count() != review.Selections.Length) throw Consent;
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            if (!state.Entries.TryGetValue(id, out var root) || !root.Preferences.Enabled || _running.ContainsKey(id)) throw Stale;
            var reachable = Graph(state, id).Select(x => x.Source.Owner.Id).ToHashSet();
            foreach (var selection in review.Selections)
                if (!reachable.Contains(selection.SourceId) || !root.Reviews.Any(r => r.SourceId == selection.SourceId &&
                    Eq.Equals(r.Name, selection.Name) && r.Fingerprint == selection.Fingerprint &&
                    r.Advice is { Category: "link", Confidence: "high" } choice && choice.TargetId == selection.TargetId)) throw Stale;
            foreach (var key in review.Selections.SelectMany(x => new[] { x.SourceId, x.TargetId }).Distinct())
            {
                if (!state.Entries.TryGetValue(key, out var entry) || entry.Profile == null) throw Stale;
                Scan(entry, ct);
            }
            var inputs = new List<DiscoveryInput>();
            var report = await BuildAsync(state, root, null, ct, inputs);
            foreach (var selection in review.Selections)
            {
                var row = report.Links.SingleOrDefault(x => x.SourceId == selection.SourceId && Eq.Equals(x.Hint.Name, selection.Name));
                if (row is not { Status: "pending", Advice: { Category: "link", Confidence: "high" } advice } ||
                    advice.TargetId != selection.TargetId || advice.Fingerprint != selection.Fingerprint ||
                    !IntegrationConfidence.CanConfirm(inputs.Single(x => x.Fingerprint == advice.Fingerprint), selection.TargetId)) throw Stale;
                await DecideAsync(state, state.Entries[row.SourceId], row.Hint,
                    new("link", row.SourceId, row.Hint.Name, selection.TargetId, Confirm: true), projects, ct);
                foreach (var owner in state.Entries.Values)
                    owner.Reviews.RemoveAll(r => r.SourceId == row.SourceId && Eq.Equals(r.Name, row.Hint.Name));
            }
            await SaveAsync(state, ct);
            ScheduleAffected(state, id);
            return await BuildAsync(state, root, null, ct);
        }
        catch (InvalidOperationException ex) when (ex.GetType() == typeof(InvalidOperationException)) { throw Stale; }
        finally { _gate.Release(); }
    }
}
