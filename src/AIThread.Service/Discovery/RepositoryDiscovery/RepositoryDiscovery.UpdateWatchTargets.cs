
namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private void UpdateWatchTargets(State state)
    {
        // Only previously scanned projects; a workspace search permits checking markers, not reading source.
        _targets = state.Entries.Values.Any(e => e.Preferences is { Enabled: true, OnChange: true })
            ? state.Entries.Values.Where(e => e.Profile != null || e.Preferences is { Enabled: true, OnChange: true })
                .Select(e => new WatchTarget(e.Owner.Id, e.Owner.Root)).ToArray()
            : [];
    }
}
