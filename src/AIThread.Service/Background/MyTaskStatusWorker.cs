using System.Data.Common;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Background;

// Reconcile even without a browser: publish approvals can expire without a thread event.
public sealed class MyTaskStatusWorker(IMyTaskService tasks, IDbContextFactory<AIThreadDbContext> dbFactory,
    IPendingApprovalStore approvals, IEventBus events, TimeProvider clock, ILogger<MyTaskStatusWorker> logger) : BackgroundService
{
    private sealed class Link(Guid id, MyTaskStatus status)
    {
        public Guid Id { get; } = id;
        public MyTaskStatus Status { get; set; } = status;
    }

    private long _revision = -1;
    private DateTimeOffset _refreshAt;
    private ILookup<Guid, Link>? _links;
    private Guid[][] _batches = [];
    private int _nextBatch;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReconcileAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException or IOException or UnauthorizedAccessException or JsonException or TimeoutException)
            {
                logger.LogWarning("My Tasks status sync failed ({ErrorType}).", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(3), clock, stoppingToken);
        }
    }

    private async Task ReconcileAsync(CancellationToken ct)
    {
        // Snapshot the revision before reading, so a concurrent relink invalidates this snapshot on the next tick.
        var revision = tasks.AutoStatusRevision;
        if (_links is null || _revision != revision || clock.GetUtcNow() >= _refreshAt)
        {
            var local = await tasks.ListAutoStatusLinksAsync(ct);
            _links = local.ToLookup(t => t.ThreadId, t => new Link(t.Id, t.Status));
            _batches = _links.Select(group => group.Key).Chunk(128).ToArray();
            _revision = revision;
            _refreshAt = clock.GetUtcNow().AddMinutes(5);
        }
        if (_batches.Length == 0) return;

        // One bounded query per pass, even for a long archive of completed tasks. Never fetch prompts or output.
        if (_nextBatch >= _batches.Length) _nextBatch = 0;
        var ids = _batches[_nextBatch++];
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var threads = await db.Threads.Where(t => ids.Contains(t.Id))
            .Select(t => new
            {
                t.Id,
                t.Status,
                Failed = t.Status == ThreadStatus.Completed && t.Tasks.Any(task => task.Status == ThreadTaskStatus.Failed)
            }).ToListAsync(ct);

        var changed = false;
        foreach (var thread in threads)
        {
            var status = thread.Status switch
            {
                ThreadStatus.RolledBack => MyTaskStatus.New,
                ThreadStatus.Completed when !thread.Failed && approvals.Find(thread.Id) is null => MyTaskStatus.Done,
                ThreadStatus.Pending or ThreadStatus.Planning or ThreadStatus.Executing or ThreadStatus.Verifying
                    or ThreadStatus.Testing or ThreadStatus.Wrapping => MyTaskStatus.InProgress,
                _ => MyTaskStatus.Waiting
            };
            foreach (var link in _links[thread.Id])
            {
                if (link.Status == status) continue;
                try
                {
                    if (!await tasks.ApplyAutoStatusAsync(link.Id, thread.Id, status, ct)) continue;
                    link.Status = status;
                    changed = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    logger.LogWarning("My Tasks status write failed ({ErrorType}).", ex.GetType().Name);
                }
            }
        }
        // The event stream is shared; task and thread details stay in the local-only API.
        if (changed) events.Publish(AppEvent.Create("mytask.status", null));
    }
}
