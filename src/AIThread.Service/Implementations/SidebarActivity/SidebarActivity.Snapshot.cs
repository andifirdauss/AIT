namespace AIThread.Service.Implementations;

public sealed partial class SidebarActivity
{
    public IReadOnlyList<string> Snapshot() => Volatile.Read(ref _snapshot);
}
