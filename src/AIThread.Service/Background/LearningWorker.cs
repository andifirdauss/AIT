using AIThread.Common.DTOs;
using AIThread.Data.Context;
using AIThread.Service.CliBackend;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Background;

// Independent of ScanWorker: never enqueue, cancel or shut down an interactive scan.
public sealed class LearningWorker(IDbContextFactory<AIThreadDbContext> projects, ILearningPolicyStore policies,
    IBackgroundLearning learning, IThreadRegistry threads, IScanQueue scans, TimeProvider clock, ILogger<LearningWorker> logger)
    : BackgroundService
{
    private readonly Dictionary<Guid, (DateTimeOffset At, bool Retry)> _attempts = new();
    private Guid _lastAttempted;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken);
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Background learning unavailable ({ErrorType}).", ex.GetType().Name);
            }
        }
    }

    private bool ForegroundBusy() => threads.ActiveCount != 0 || scans.List().Any(j => j.State is "queued" or "running" or "stopping");

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        if (threads.ActiveCount != 0) return;
        var settings = policies.GetAll();
        if (!settings.Values.Any(p => p.Background) || ForegroundBusy()) return;
        var global = settings[Guid.Empty];
        List<Guid> ids;
        await using (var db = await projects.CreateDbContextAsync(cancellationToken))
            ids = await db.Projects.OrderBy(p => p.Id).Select(p => p.Id).ToListAsync(cancellationToken);

        if (_attempts.Count != 0)
            foreach (var removed in _attempts.Keys.Except(ids)) _attempts.Remove(removed);

        // Resume after the last attempt, not the first project, even when every idle window is short.
        var start = ids.IndexOf(_lastAttempted) + 1;
        using var background = CliSlots.Background();
        for (var i = 0; i < ids.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = ids[(start + i) % ids.Count];
            try
            {
                var policy = settings.TryGetValue(id, out var local) ? local : global;
                if (!policy.Background) continue;
                if (_attempts.TryGetValue(id, out var last))
                {
                    var minutes = last.Retry ? Math.Min(5, policy.IntervalMinutes) : policy.IntervalMinutes;
                    if (clock.GetUtcNow() - last.At < TimeSpan.FromMinutes(minutes)) continue;
                }
                if (ForegroundBusy()) return;
                if (policies.Get(id) != policy) continue; // A previous project may have taken minutes.
                _lastAttempted = id;
                var completed = await LearnWhileIdleAsync(id, policy, cancellationToken);
                if (!completed && ForegroundBusy()) return;
                _attempts[id] = (clock.GetUtcNow(), !completed);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // A broken checkpoint or unreachable provider must not block other checkouts or expose their paths.
                _attempts[id] = (clock.GetUtcNow(), true);
                logger.LogWarning("Learning deferred for {ProjectId} ({ErrorType}).", id, ex.GetType().Name);
            }
        }
    }

    private async Task<bool> LearnWhileIdleAsync(Guid id, LearningPolicy policy, CancellationToken cancellationToken)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Bound a single turn even if a provider is slow. Completed batches are checkpointed by the learner.
        var deadline = clock.GetUtcNow().AddMinutes(10);
        var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), clock);
        var monitor = MonitorAsync();
        try
        {
            if (!await learning.CanLearnAsync(id, source.Token)) return false;
            source.Token.ThrowIfCancellationRequested();
            if (ForegroundBusy() || policies.Get(id) != policy) return false;
            await learning.LearnAsync(id, policy, source.Token);
            return !source.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // A preempted project keeps its place as due. It will be retried after the others get a turn.
            return false;
        }
        finally
        {
            timer.Dispose();
            await monitor;
        }

        async Task MonitorAsync()
        {
            while (await timer.WaitForNextTickAsync())
            {
                var stop = true;
                try { stop = clock.GetUtcNow() >= deadline || ForegroundBusy() || policies.Get(id) != policy; }
                finally { if (stop) await source.CancelAsync(); }
                if (stop) return;
            }
        }
    }
}
