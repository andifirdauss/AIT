using Microsoft.Extensions.Logging;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    public async Task RunAsync(CancellationToken ct)
    {
        // Resume interrupted scans without opting legacy projects into a new source scan.
        try
        {
            var state = await LoadAsync(ct);
            foreach (var entry in state.Entries.Values.Where(e => e.Dirty)) Schedule(entry.Owner.Id);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogWarning(ex, "Cannot resume project discovery"); }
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
                    entry.Dirty = true;
                    await SaveAsync(state, ct);
                    Scan(entry, ct);
                    await SaveAsync(state, ct);
                }
                finally { _gate.Release(); }
                events.Publish(AppEvent.Create(AppEventTypes.ProjectChanged, new { id, action = "discovery" }));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogWarning(ex, "Repository discovery failed for {Id}", id); }
        }
    }
}
