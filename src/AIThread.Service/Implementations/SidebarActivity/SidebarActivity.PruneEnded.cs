namespace AIThread.Service.Implementations;

public sealed partial class SidebarActivity
{
    private void PruneEnded(DateTime now)
    {
        while (_ended.TryPeek(out var work) && now - work.EndedAt >= Retention)
            _ended.Dequeue();
    }
}
