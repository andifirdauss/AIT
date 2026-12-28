using AIThread.Common.DTOs;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private async Task<IntegrationAdvice> ValidateSelectionAsync(State state, Entry root, DiscoveryAction action, CancellationToken ct)
    {
        if (!root.Preferences.Enabled || _running.ContainsKey(root.Owner.Id) || !state.Entries.TryGetValue(action.SourceId, out var source) ||
            !root.Reviews.Any(r => r.SourceId == action.SourceId && Eq.Equals(r.Name, action.Name) &&
                r.Fingerprint == action.Fingerprint && r.Advice?.TargetId == action.TargetId)) throw Stale;
        Scan(source, ct);
        if (action.TargetId is Guid id)
        {
            if (!state.Entries.TryGetValue(id, out var target)) throw Stale;
            if (target.Profile != null) Scan(target, ct);
        }
        var report = await BuildAsync(state, root, null, ct);
        var row = report.Links.SingleOrDefault(r => r.SourceId == action.SourceId && Eq.Equals(r.Hint.Name, action.Name));
        if (row?.Advice is not { } advice || advice.Fingerprint != action.Fingerprint) throw Stale;
        return advice;
    }
}
