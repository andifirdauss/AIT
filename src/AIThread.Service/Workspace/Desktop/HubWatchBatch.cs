using AIThread.Service.Desktop;

namespace AIThread.Service.Workspace.Desktop;

// FileSystemWatcher can deliver several notifications for one save. Bound pending metadata
// even during a checkout, and keep inbox signals independent of the source-name budget.
public sealed class HubWatchBatch(string root, bool files)
{
    internal const int MaxFiles = 40;
    private const string Inbox = HubFiles.Inbox + "/";
    private readonly Lock _gate = new();
    private readonly HashSet<string> _paths = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private bool _refresh = files; // Include any inbox left while AIT was offline.

    public void Record(object sender, FileSystemEventArgs change)
    {
        if (change is RenamedEventArgs rename) Add(rename.OldName, false);
        Add(change.Name, change.ChangeType != WatcherChangeTypes.Deleted);
    }

    private void Add(string? name, bool written)
    {
        if (string.IsNullOrEmpty(name)) return;
        var path = name.Replace('\\', '/');
        if (files && written && path.StartsWith(Inbox, StringComparison.OrdinalIgnoreCase)
            && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && path.IndexOf('/', Inbox.Length) < 0)
        {
            lock (_gate) _refresh = true;
            return;
        }
        if (!HubWatchPaths.IsCandidate(path)) return;
        lock (_gate)
            if (_paths.Count < MaxFiles) _paths.Add(path);
    }

    public bool TakeRefresh()
    {
        lock (_gate)
        {
            var pending = _refresh;
            _refresh = false;
            return pending;
        }
    }

    public IReadOnlyList<string> TakeFiles()
    {
        List<string> paths;
        lock (_gate)
        {
            if (_paths.Count == 0) return [];
            paths = [.. _paths];
            _paths.Clear();
        }
        paths.RemoveAll(path => !HubWatchPaths.IsSafeFile(root, path));
        return paths;
    }
}
