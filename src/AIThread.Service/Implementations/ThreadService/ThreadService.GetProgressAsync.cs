using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class ThreadService
{
    public async Task<ThreadProgressDto?> GetProgressAsync(Guid id, CancellationToken cancellationToken = default, bool history = false)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        // History uses the persisted stage clocks and task intervals; do not load prompts, task bodies, diffs or chat packs.
        var row = await db.Threads.AsNoTracking().Where(t => t.Id == id).Select(t => new
        {
            Project = t.Project != null ? t.Project.Name : null,
            t.Status, t.CreatedAt, t.CompletedAt, t.TotalMs, t.PlanningMs, t.ExecutionWallMs, t.VerificationMs,
            t.TestingMs, t.WrappingMs, t.VerificationJson, t.UnitTestJson, t.TestingJson,
            t.ProjectId, t.RetryCount, t.PlanningModelMs, t.PlanningToolMs, t.PlanningQueueMs,
            Benchmark = history && t.RetryCount == 0 ? t.BenchmarkJson : null,
            Changed = db.ThreadFileSnapshots.Count(s => s.ThreadRunId == id && (s.Removed ? s.Existed : s.AfterHash != null && s.AfterHash != s.OriginalHash)),
            Tasks = t.Tasks.Where(task => task.Order >= 0).OrderBy(task => task.Order).ThenBy(task => task.TaskKey)
                .Select(task => new { task.TaskKey, task.FilePath, task.Status, task.StartedAt, task.CompletedAt, task.NodeId }).ToList()
        }).FirstOrDefaultAsync(cancellationToken);
        if (row is null) return null;
        var tasks = row.Tasks.Select(t => ThreadProgress.TaskOf(t.TaskKey, t.FilePath, t.Status, t.StartedAt, t.CompletedAt)).ToArray();
        var enabled = (await settings.GetRuntimeAsync(cancellationToken)).StreamProgressToClient;
        var state = registry.Progress(id);
        ProgressMeasurements? measurements = null;
        if (history && ThreadProgress.IsFinal(row.Status) && row.Status != ThreadStatus.AwaitingInput && state?.IsStarting != true)
        {
            var sample = ThreadBenchmark.Read(row.Benchmark);
            if (sample?.AnswerMs != row.TotalMs || row.TotalMs is null) sample = null;
            var patterns = row.ProjectId is { } project && project != Guid.Empty && row.Status == ThreadStatus.Completed
                && sample is { AnswerMs: > 0, Workflow.Path: not null, Kind: not "unknown" and not null }
                ? await ProgressPatternsAsync(db, project, id, row.CreatedAt, sample, cancellationToken) : [];
            var nodes = row.Tasks.Where(t => t.NodeId.HasValue && t.NodeId != Guid.Empty && t.StartedAt.HasValue && !FinalReport.IsFixTask(t.TaskKey))
                .Select(t => t.NodeId).Distinct().Count();
            measurements = new(row.PlanningModelMs, row.PlanningToolMs, row.PlanningQueueMs, nodes, row.RetryCount, sample, patterns);
        }
        return ThreadProgress.Create(id, row.Project, row.Status, row.CreatedAt, row.CompletedAt, row.TotalMs, row.PlanningMs,
            row.ExecutionWallMs, row.VerificationMs, row.TestingMs, row.WrappingMs, tasks, row.VerificationJson,
            row.UnitTestJson, row.TestingJson, state, enabled, row.Changed, measurements, history);
    }
}
