using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    private async Task<ExecutorRoutingSnapshot> LoadAsync(AIThreadDbContext db, Guid? projectId, IReadOnlyList<AiNode> pool,
        string scope, bool report, bool automaticScheduling, CancellationToken cancellationToken)
    {
        var mode = await db.SystemSettings.AsNoTracking().Where(s => s.Id == SystemSetting.SingletonId)
            .Select(s => s.ExecutorRoutingMode).SingleOrDefaultAsync(cancellationToken);
        if (mode is not (ExecutorRoutingMode.Adaptive or ExecutorRoutingMode.Recommendation)) mode = ExecutorRoutingMode.Capacity;
        if (!report && !automaticScheduling && mode == ExecutorRoutingMode.Capacity) return new ExecutorRoutingSnapshot(mode, scope, []);

        var samples = new List<Sample>();
        // One model cannot win a comparison, but its verified durations still distinguish task profiles.
        if (projectId.HasValue && pool.Count > 0 && (report || pool.Count > 1 || automaticScheduling || mode == ExecutorRoutingMode.Adaptive))
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var cutoff = now.AddDays(-Days);
            var history = db.Threads.AsNoTracking().Where(t => t.ProjectId == projectId && t.CreatedAt >= cutoff
                    && (t.Status == ThreadStatus.Completed || t.Status == ThreadStatus.RolledBack) && t.CompletedAt != null && t.RetryCount == 0
                    && t.BenchmarkJson != null && t.PlanJson != null)
                .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).Take(HistoryLimit)
                .Select(t => new { t.Id, t.CreatedAt, t.BenchmarkJson, Rollback = t.Status == ThreadStatus.RolledBack || t.RolledBackAt != null })
                .AsAsyncEnumerable();
            await foreach (var row in history.WithCancellation(cancellationToken))
            {
                if (ThreadBenchmark.Read(row.BenchmarkJson) is not { AnswerMs: not null, Tasks: > 0, ExecutorEvidence: { Tasks: { Count: > 0 } } evidence } run
                    || evidence.Scope != scope || evidence.Tasks.Count > run.Tasks) continue;
                // A developer reverting a joint change isn't evidence against any particular participant.
                if (row.Rollback && run.Tasks != 1) continue;
                var weight = Math.Pow(0.5, Math.Max(0, (now - row.CreatedAt).TotalDays) / HalfLifeDays);
                foreach (var task in evidence.Tasks)
                {
                    if (task is not { Model.Length: > 0, TaskKey.Length: > 0 } || FinalReport.IsFixTask(task.TaskKey)) continue;
                    var comparable = !row.Rollback && !task.Corrected && task.FirstPass.HasValue && task.Check is { } check
                        && check.IndexOf(':') is > 0 and var separator && separator < check.Length - 1
                        && check[..separator] is "target" or "issue" or "review" or "build" or "build+review" or "app"
                        && (task.FirstPass == false || run is { FirstPass: true, FixRounds: 0 } && run.Succeeded == run.Tasks);
                    var eligible = comparable || !task.FirstPass.HasValue ? task : task with { FirstPass = null, Check = null };
                    // Estimate completion time only from successful, verified initial changes. Duration already includes
                    // in-task corrections. A fallback does not provide a duration for the new or original node.
                    if (row.Rollback || run.FirstPass != true || run.FixRounds != 0 || run.Succeeded != run.Tasks)
                        eligible = eligible with { DurationMs = null };
                    samples.Add(new Sample(row.Id, eligible, weight, row.Rollback));
                }
            }
            if (samples.Count > 0) await AddProfilesAsync(db, samples, cancellationToken);
        }
        var unavailable = report ? pool.ToDictionary(n => n.Id, n => !ExecutorAvailability.Ready(health.Get(n.Model).Status)
            ? "health" : limiter.Available(n) == 0 ? "full" : null) : null;
        var byKind = samples.ToLookup(s => s.Task.Kind);
        var kinds = new List<ExecutorKindDto>();
        foreach (var kind in ExecutorEvidence.Kinds)
        {
            var rows = byKind[kind];
            var profiles = rows.Where(s => s.Profile != null).GroupBy(s => s.Profile!)
                .Select(group => Compare(kind, pool, group, unavailable, group.Key)).ToList();
            if (profiles.Count == 1 && rows.All(s => s.Profile != null))
            {
                kinds.Add(profiles[0] with { Profile = null, Profiles = profiles });
                continue;
            }
            // The headline is descriptive only across heterogeneous tasks. Do not advertise a pooled winner.
            kinds.Add(Compare(kind, pool, rows, unavailable, profiles: profiles.Count == 0 ? null : profiles));
        }
        return new ExecutorRoutingSnapshot(mode, scope, kinds);
    }
}
