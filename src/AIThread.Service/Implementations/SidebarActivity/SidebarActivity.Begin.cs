using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class SidebarActivity
{
    public IDisposable Begin(SidebarArea areas)
    {
        var lease = new Lease(this, areas);
        Change(areas, 1);
        return lease;
    }
}
