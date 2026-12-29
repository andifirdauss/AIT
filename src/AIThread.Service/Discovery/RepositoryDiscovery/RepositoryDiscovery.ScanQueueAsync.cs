using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private async Task ScanQueueAsync(CancellationToken ct)
    {
        await foreach (var id in _queue.Reader.ReadAllAsync(ct))
        {
            _waiting.TryRemove(id, out _);
            try
            {
                await _gate.WaitAsync(ct);
                try
                {
                    var state = await LoadAsync(ct);
                    if (!state.Entries.TryGetValue(id, out var entry)) continue;
                    var previous = new Entry(entry.Owner) { Profile = entry.Profile };
                    using var activity = sidebar?.Begin(SidebarArea.Project, SidebarOperation.ScanIntegrations);
                    entry.Dirty = true;
                    await SaveAsync(state, ct);
                    Scan(entry, ct);
                    await SaveAsync(state, ct);
                    ScheduleAffected(state, id, previous);
                }
                finally { _gate.Release(); }
                events.Publish(AppEvent.Create(AppEventTypes.ProjectChanged, new { id, action = "discovery" }));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogWarning(ex, "Repository discovery failed for {Id}", id); }
        }
    }
}
