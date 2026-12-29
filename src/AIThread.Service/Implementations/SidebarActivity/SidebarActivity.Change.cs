using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class SidebarActivity
{
    // Caller holds _gate so area counts and work lifetimes change together.
    private void Change(SidebarArea areas, int delta, long id, SidebarOperation operation)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        PruneEnded(now);
        var keys = delta > 0 ? new List<string>() : null;
        var changed = false;
        for (var i = 0; i < Areas.Length; i++)
        {
            if ((areas & Areas[i]) == 0) continue;
            keys?.Add(Keys[i]);
            var before = _counts[i];
            _counts[i] += delta;
            changed |= (before == 0) != (_counts[i] == 0);
        }

        if (keys is not null)
            _active.Add(id, new SidebarWork(id, keys.AsReadOnly(), operation.ToString(), now, null));
        else
        {
            _active.Remove(id, out var work);
            _ended.Enqueue(work! with { EndedAt = now });
        }

        if (changed)
        {
            var snapshot = new List<string>(Keys.Length);
            for (var i = 0; i < _counts.Length; i++)
                if (_counts[i] > 0) snapshot.Add(Keys[i]);
            Volatile.Write(ref _snapshot, snapshot.AsReadOnly());
            events.Publish(AppEvent.Create(AppEventTypes.SidebarActivity, null));
        }
        events.Publish(AppEvent.Create(AppEventTypes.SidebarWork, null));
    }
}
