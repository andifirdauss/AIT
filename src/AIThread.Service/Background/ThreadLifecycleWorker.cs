using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Background;

// Keeps thread state honest across restarts of a background instance. On start, threads left running by a process
// that ended abruptly (logoff, crash, forced stop) are closed as cancelled, and so are threads that were waiting on a
// planner question (the question lived in memory). While running, questions left unanswered too long are closed. On
// graceful stop, running threads are cancelled and given time to record that before the process exits.
public sealed class ThreadLifecycleWorker(
    IDbContextFactory<AIThreadDbContext> dbFactory,
    IThreadRegistry registry,
    IPendingQuestionStore questions,
    IEventBus eventBus,
    IActivityLogService activityLog,
    ILogger<ThreadLifecycleWorker> logger) : IHostedService
{
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan QuestionSweepInterval = TimeSpan.FromMinutes(5);

    private readonly CancellationTokenSource _stopping = new();
    private Task? _sweep;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await CloseLeftoversAsync(cancellationToken);
        _sweep = SweepQuestionsAsync(_stopping.Token);
    }

    private async Task CloseLeftoversAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var now = DateTime.UtcNow;

            // No plan is dispatched at startup. Close only the interrupted runs and their in-flight rows, never
            // unrelated threads or successful tasks. The developer explicitly chooses whether to resume later.
            var interrupted = await db.Threads.AsNoTracking()
                .Where(t => t.Status == ThreadStatus.Pending || t.Status == ThreadStatus.Planning || t.Status == ThreadStatus.AwaitingInput
                            || t.Status == ThreadStatus.Executing || t.Status == ThreadStatus.Verifying || t.Status == ThreadStatus.Testing
                            || t.Status == ThreadStatus.Wrapping)
                .Select(t => new { t.Id, t.Status, t.Source, t.SessionId, t.PlanJson,
                    Done = t.Tasks.Where(r => r.Order > 0 && r.Status == ThreadTaskStatus.Succeeded).Select(r => r.TaskKey).ToList() })
                .ToListAsync(cancellationToken);
            if (interrupted.Count == 0) return;

            foreach (var thread in interrupted)
            {
                var waiting = thread.Status == ThreadStatus.AwaitingInput;
                var reason = waiting
                    ? Lang.T("AIT dimulai ulang sebelum pertanyaan planner dijawab. Izin yang tertunda tidak diberikan.",
                        "AIT restarted before the planner's question was answered. No pending permission was granted.")
                    : Lang.T("AIT berhenti saat thread ini berjalan.", "AIT stopped while this thread was running.");
                reason += RetryReply.Interruption(thread.Source, thread.SessionId, thread.PlanJson, thread.Done);
                await db.ThreadTasks.Where(t => t.ThreadRunId == thread.Id && (t.Status == ThreadTaskStatus.Pending || t.Status == ThreadTaskStatus.Running))
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, ThreadTaskStatus.Cancelled)
                        .SetProperty(t => t.CompletedAt, now).SetProperty(t => t.UpdatedAt, now), cancellationToken);
                await db.Threads.Where(t => t.Id == thread.Id && t.Status == thread.Status)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, ThreadStatus.Cancelled).SetProperty(t => t.Error, reason)
                        .SetProperty(t => t.FinalResponse, (string?)null).SetProperty(t => t.CompletedAt, now).SetProperty(t => t.UpdatedAt, now), cancellationToken);
            }
            activityLog.Warn("thread", Lang.T($"{interrupted.Count} thread dari sesi sebelumnya dihentikan. Tugas yang berhasil tetap tersimpan.",
                $"{interrupted.Count} threads from the previous session stopped. Successful tasks were preserved."));
        }
        catch (Exception ex)
        {
            // Database problems are already reported by the migration step and the dashboard.
            logger.LogWarning(ex, "Could not close threads left over from a previous run.");
        }
    }

    private async Task SweepQuestionsAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(QuestionSweepInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                var expired = questions.TakeExpired();
                if (expired.Count == 0) continue;
                try
                {
                    var closed = await UnansweredQuestions.CloseAsync(dbFactory, eventBus, expired.Select(q => q.ThreadId).ToList(),
                        Lang.T($"Pertanyaan planner tidak dijawab dalam {PendingQuestionStore.Lifetime.TotalHours:0} jam.", $"The planner question was not answered within {PendingQuestionStore.Lifetime.TotalHours:0} hours."));
                    if (closed > 0) activityLog.Info("thread", Lang.T($"{closed} thread ditutup karena pertanyaan planner tidak dijawab.", $"{closed} threads closed because the planner question was not answered."));
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not close threads with unanswered planner questions.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        if (_sweep is not null) await _sweep;

        // Dashboard and Telegram threads already follow ApplicationStopping; CLI threads follow their request.
        var cancelled = registry.CancelAll();
        if (cancelled == 0) return;

        logger.LogInformation("Shutting down: cancelled {Count} running thread(s).", cancelled);
        try
        {
            if (!await registry.WaitForIdleAsync(DrainTimeout, cancellationToken))
                logger.LogWarning("{Count} thread(s) did not finish cancelling before shutdown.", registry.ActiveCount);
        }
        catch (OperationCanceledException)
        {
            // Host shutdown timeout reached.
        }
    }
}
