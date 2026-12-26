using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    private async Task<ExecutorRoutingSnapshot> LoadAsync(AIThreadDbContext db, Guid? projectId, IReadOnlyList<AiNode> pool,
        string scope, bool report, CancellationToken cancellationToken)
    {
        var mode = await db.SystemSettings.AsNoTracking().Where(s => s.Id == SystemSetting.SingletonId)
            .Select(s => s.ExecutorRoutingMode).SingleOrDefaultAsync(cancellationToken);
        if (mode is not (ExecutorRoutingMode.Adaptive or ExecutorRoutingMode.Recommendation)) mode = ExecutorRoutingMode.Capacity;
        if (!report && mode == ExecutorRoutingMode.Capacity) return new ExecutorRoutingSnapshot(mode, scope, []);

        var samples = new List<(int Thread, ExecutorTaskSampleDto Task)>();
        if (projectId.HasValue && pool.Count > 0 && (report || pool.Count > 1))
        {
            var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-Days);
            var history = db.Threads.AsNoTracking().Where(t => t.ProjectId == projectId && t.CreatedAt >= cutoff
                    && t.Status == ThreadStatus.Completed && t.CompletedAt != null && t.RolledBackAt == null && t.RetryCount == 0
                    && t.BenchmarkJson != null && t.PlanJson != null)
                .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).Take(HistoryLimit)
                .Select(t => t.BenchmarkJson).AsAsyncEnumerable();
            await foreach (var json in history.WithCancellation(cancellationToken))
            {
                if (ThreadBenchmark.Read(json) is not { AnswerMs: not null, Tasks: > 0, ExecutorEvidence: { Tasks: { Count: > 0 } } evidence } run
                    || evidence.Scope != scope || evidence.Tasks.Count > run.Tasks) continue;
                // Several tasks of one kind from the same model in one plan are not independent trials.
                // Retain all for the breakdown, but reduce them to one verdict per regime for comparison.
                var thread = samples.Count;
                foreach (var task in evidence.Tasks)
                {
                    if (task is not { Model.Length: > 0, TaskKey.Length: > 0 } || FinalReport.IsFixTask(task.TaskKey)) continue;
                    var comparable = !task.Corrected && task.FirstPass.HasValue && task.Check is { } check
                        && check.IndexOf(':') is > 0 and var separator && separator < check.Length - 1
                        && check[..separator] is "target" or "issue" or "review" or "build" or "build+review" or "app"
                        && (task.FirstPass == false || run is { FirstPass: true, FixRounds: 0 } && run.Succeeded == run.Tasks);
                    samples.Add((thread, comparable || !task.FirstPass.HasValue ? task : task with { FirstPass = null, Check = null }));
                }
            }
        }
        var unavailable = report ? pool.ToDictionary(n => n.Id, n => !ExecutorAvailability.Ready(health.Get(n.Model).Status)
            ? "health" : limiter.Available(n) == 0 ? "full" : null) : null;
        return new ExecutorRoutingSnapshot(mode, scope, ExecutorEvidence.Kinds.Select(kind => Compare(kind, pool, samples, unavailable)).ToList());
    }
}
