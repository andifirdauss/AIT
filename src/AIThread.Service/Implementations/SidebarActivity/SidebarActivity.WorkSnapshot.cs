using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class SidebarActivity
{
    public IReadOnlyList<SidebarWork> WorkSnapshot()
    {
        lock (_gate)
        {
            PruneEnded(_clock.GetUtcNow().UtcDateTime);
            if (_active.Count + _ended.Count == 0) return [];

            var snapshot = new SidebarWork[_active.Count + _ended.Count];
            _active.Values.CopyTo(snapshot, 0);
            _ended.CopyTo(snapshot, _active.Count);
            return snapshot;
        }
    }
}
