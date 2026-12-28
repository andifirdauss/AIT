namespace AIThread.Service.Interfaces;

[Flags]
public enum SidebarArea
{
    None = 0,
    Dashboard = 1 << 0,
    MyTasks = 1 << 1,
    Project = 1 << 2,
    Memory = 1 << 3,
    BusinessMemory = 1 << 4,
    Setup = 1 << 5,
    Node = 1 << 6,
    Skill = 1 << 7,
    Cli = 1 << 8,
    Setting = 1 << 9
}

public interface ISidebarActivity
{
    IDisposable Begin(SidebarArea areas);
    IReadOnlyList<string> Snapshot();
    void RecordLog();
}
