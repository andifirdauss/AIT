using Microsoft.Extensions.Logging;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    public async Task RunAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var state = await LoadAsync(ct);
            UpdateWatchTargets(state);
            // Reconcile changes made while AIT was offline, without opting legacy projects in.
            foreach (var entry in state.Entries.Values.Where(e => e.Dirty)) Schedule(entry.Owner.Id);
            foreach (var target in _targets) Schedule(target.Id);
            foreach (var entry in state.Entries.Values.Where(e => e.Preferences.Enabled && !e.Preferences.OnChange && e.Profile == null))
                Enqueue(entry.Owner.Id);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogWarning(ex, "Cannot resume project discovery"); }
        finally { _gate.Release(); }
        await Task.WhenAll(ScanQueueAsync(ct), WatchAsync(ct), ProcessJobsAsync(ct));
    }
}
