using System.Collections.Concurrent;
using AIThread.Service.Security;
using AIThread.Service.Workspace;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private async Task WatchAsync(CancellationToken ct)
    {
        var watches = new Dictionary<WatchTarget, FileSystemWatcher>();
        var changed = new ConcurrentDictionary<WatchTarget, DateTime>();
        var failed = new ConcurrentDictionary<WatchTarget, byte>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var active = _targets.ToHashSet();
                foreach (var target in watches.Keys.ToArray())
                {
                    if (active.Contains(target) && !failed.TryRemove(target, out _) && Directory.Exists(target.Root)) continue;
                    watches[target].Dispose();
                    watches.Remove(target);
                }
                foreach (var target in active)
                {
                    if (watches.ContainsKey(target) || !Directory.Exists(target.Root)) continue;
                    FileSystemWatcher? watcher = null;
                    try
                    {
                        var root = RepositoryFolders.Validate(target.Root);
                        if (SecretPaths.IsProtected(root, null, null)) continue;
                        watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true,
                            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
                        void OnChange(object sender, FileSystemEventArgs args)
                        {
                            if (args.Name == null) return;
                            var name = args.Name.Replace('\\', '/');
                            if (name == ProjectKeyResolver.OverrideFile || !WorkspaceScope.IsIgnoredRelativePath(name) &&
                                !name.StartsWith(".git/", StringComparison.OrdinalIgnoreCase) && !name.StartsWith(".aithread/", StringComparison.OrdinalIgnoreCase))
                                changed[target] = DateTime.UtcNow;
                        }
                        watcher.Created += OnChange;
                        watcher.Changed += OnChange;
                        watcher.Deleted += OnChange;
                        watcher.Renamed += OnChange;
                        watcher.Error += (_, _) => { failed[target] = 1; changed[target] = DateTime.UtcNow; };
                        watcher.EnableRaisingEvents = true;
                        watches.Add(target, watcher);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                    {
                        watcher?.Dispose();
                        log.LogDebug(ex, "Cannot watch discovery project {Id}", target.Id);
                    }
                }
                foreach (var item in changed)
                    if (item.Value <= DateTime.UtcNow.AddSeconds(-2) && changed.TryRemove(item) && active.Contains(item.Key))
                        Schedule(item.Key.Id);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
        finally { foreach (var watcher in watches.Values) watcher.Dispose(); }
    }
}
