using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskCatalog
{
    private static string? GitRoot(string path)
    {
        for (DirectoryInfo? current = new(path); current is not null && !ProjectLocator.IsBlockedRoot(current.FullName); current = current.Parent)
            if (Path.Exists(Path.Combine(current.FullName, ".git"))) return current.FullName;
        return null;
    }
}
