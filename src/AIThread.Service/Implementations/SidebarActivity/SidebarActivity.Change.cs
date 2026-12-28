using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class SidebarActivity
{
    private void Change(SidebarArea areas, int delta)
    {
        lock (_gate)
        {
            var changed = false;
            for (var i = 0; i < Areas.Length; i++)
            {
                if ((areas & Areas[i]) == 0) continue;
                var before = _counts[i];
                _counts[i] += delta;
                changed |= (before == 0) != (_counts[i] == 0);
            }
            if (!changed) return;

            var snapshot = new List<string>(Keys.Length);
            for (var i = 0; i < _counts.Length; i++)
                if (_counts[i] > 0) snapshot.Add(Keys[i]);
            Volatile.Write(ref _snapshot, snapshot.AsReadOnly());
            events.Publish(AppEvent.Create(AppEventTypes.SidebarActivity, null));
        }
    }
}
