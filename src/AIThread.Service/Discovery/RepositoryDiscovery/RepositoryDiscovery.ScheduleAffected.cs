
using AIThread.Common.DTOs;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private void ScheduleAffected(State state, Guid changed, Entry? previous = null)
    {
        if (!state.Entries.TryGetValue(changed, out var target)) return;
        foreach (var root in state.Entries.Values)
        {
            if (root.Preferences is not { Enabled: true, OnChange: true }) continue;
            if (root.Owner.Id == changed || root.Reviews.Any(r => r.SourceId == changed || r.Advice?.TargetId == changed) ||
                Graph(state, root.Owner.Id).Any(x => x.Source.Owner.Id == changed ||
                    x.Source.Profile?.Hints.Any(h => Matches(target, h) || previous != null && Matches(previous, h)) == true))
                Enqueue(root.Owner.Id, rescan: false);
        }
        static bool Matches(Entry entry, IntegrationHint hint) =>
            RepositoryFolders.Matches(hint.Name, entry.Owner.Name) ||
            entry.Profile?.Names.Any(n => RepositoryFolders.Matches(hint.Name, n)) == true ||
            entry.Profile?.Contracts.Intersect(hint.Contracts, Eq).Any() == true;
    }
}
