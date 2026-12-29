using AIThread.Service.Interfaces;
using AIThread.Service.Workspace.Desktop;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Background;

// Desktop activity means only that a file or the local HEAD changed. It says nothing about
// prompts, authors or which editor was used. Files controls the inbox/context bridge only.
public sealed class HubWatchWorker(IKnowledgeHub hub, ILogger<HubWatchWorker> logger) : BackgroundService
{
    private static readonly TimeSpan ReconcileEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(3);
    private readonly Dictionary<Guid, Watch> _watches = [];
    private readonly SemaphoreSlim _maintenance = new(2);

    private sealed class Watch(HubWatchTarget target, CancellationToken stoppingToken)
    {
        public HubWatchTarget Target => target;
        public HubHeadCheckpoint Head { get; } = HubHeadCheckpoint.For(target.ProjectId);
        public HubWatchBatch Batch { get; } = new(target.RootPath, target.Files);
        public FileSystemWatcher? Listener;
        public volatile bool Failed;
        public CancellationTokenSource Stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        public Task Observe = Task.CompletedTask, Poll = Task.CompletedTask, Refresh = Task.CompletedTask;
        public DateTime NextPoll, NextRefresh;

        public async Task CloseAsync()
        {
            Stop.Cancel();
            Listener?.Dispose();
            await Task.WhenAll(Observe, Poll, Refresh);
            Stop.Dispose();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextSync = DateTime.MinValue;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (DateTime.UtcNow >= nextSync)
                {
                    try { await ReconcileAsync(stoppingToken); }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning(ex, "Unable to reconcile desktop project watches");
                    }
                    nextSync = DateTime.UtcNow + ReconcileEvery;
                }
                foreach (var watch in _watches.Values)
                    if (!watch.Head.Revoked) Tick(watch, DateTime.UtcNow);
                await Task.Delay(_watches.Count == 0 ? ReconcileEvery : TimeSpan.FromSeconds(1), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            foreach (var watch in _watches.Values) await watch.CloseAsync();
            _maintenance.Dispose();
        }
    }

    private async Task ReconcileAsync(CancellationToken ct)
    {
        await hub.ReconcileProjectsAsync(ct);
        var targets = (await hub.TargetsAsync(ct)).ToDictionary(t => t.ProjectId);
        foreach (var (id, watch) in _watches.ToArray())
        {
            targets.TryGetValue(id, out var target);
            if (!watch.Head.Revoked && target == watch.Target && Available(watch.Target.RootPath)) continue;
            _watches.Remove(id);
            await watch.CloseAsync();
            // Keep the baseline on a temporary disconnect or when only bridge options change.
            if (target?.RootPath != watch.Target.RootPath) watch.Head.Clear();
        }
        foreach (var target in targets.Values)
        {
            if (!_watches.TryGetValue(target.ProjectId, out var watch))
            {
                if (!Available(target.RootPath)) continue;
                _watches[target.ProjectId] = watch = new Watch(target, ct);
            }
            if (watch.Listener is not null && !watch.Failed) continue;
            watch.Listener?.Dispose();
            watch.Listener = null;
            watch.Failed = false;
            try
            {
                var listener = watch.Listener = new FileSystemWatcher(target.RootPath)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                    InternalBufferSize = 32 * 1024
                };
                listener.Created += watch.Batch.Record;
                listener.Changed += watch.Batch.Record;
                listener.Deleted += watch.Batch.Record;
                listener.Renamed += watch.Batch.Record;
                listener.Error += (_, _) => watch.Failed = true;
                listener.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                watch.Failed = true;
                logger.LogDebug(ex, "Could not attach desktop watcher for project {ProjectId}", target.ProjectId);
            }
        }
    }

    private static bool Available(string root) => new DirectoryInfo(root) is { Exists: true } folder
        && (folder.Attributes & FileAttributes.ReparsePoint) == 0;

    // One in-flight operation per kind and project. Neither Git nor a slow context export
    // holds up the first file notification in other projects or consumes the file queue.
    private void Tick(Watch watch, DateTime now)
    {
        var target = watch.Target;
        if (watch.Observe.IsCompleted && watch.Batch.TakeFiles() is { Count: > 0 } paths)
            watch.Observe = RunAsync(watch, ct => hub.ObserveAsync(target.ProjectId, paths, null, ct), maintenance: false);

        if (watch.Poll.IsCompleted && now >= watch.NextPoll)
        {
            watch.NextPoll = now + PollEvery;
            watch.Poll = RunAsync(watch, ct => watch.Head.PollAsync(target.RootPath,
                (files, sha) => hub.ObserveAsync(target.ProjectId, files, sha, ct), ct));
        }
        // Reminders also run for MCP-only projects; inbox polling remains opt-in.
        if (watch.Refresh.IsCompleted && (watch.Batch.TakeRefresh() || now >= watch.NextRefresh))
        {
            watch.NextRefresh = now + RefreshEvery;
            watch.Refresh = RunAsync(watch, ct => hub.RefreshAsync(target.ProjectId, ct));
        }
    }

    private async Task RunAsync(Watch watch, Func<CancellationToken, Task> action, bool maintenance = true)
    {
        var ct = watch.Stop.Token;
        try
        {
            if (maintenance) await _maintenance.WaitAsync(ct);
            try
            {
                if (!watch.Head.Revoked) await action(ct);
            }
            finally { if (maintenance) _maintenance.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Desktop activity processing failed for project {ProjectId}", watch.Target.ProjectId);
        }
    }
}
