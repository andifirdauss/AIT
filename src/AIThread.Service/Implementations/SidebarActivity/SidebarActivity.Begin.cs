using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class SidebarActivity
{
    public IDisposable Begin(SidebarArea areas, SidebarOperation operation)
    {
        lock (_gate)
        {
            var id = ++_nextId;
            Change(areas, 1, id, operation);
            return new Lease(this, areas, id, operation);
        }
    }
}
