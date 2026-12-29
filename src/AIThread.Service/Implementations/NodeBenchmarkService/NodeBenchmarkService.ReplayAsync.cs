using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeBenchmarkService
{
    public async Task<WorkflowReplayDto> ReplayAsync(Guid threadId, int slots, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var run = await db.Threads.AsNoTracking().Where(t => t.Id == threadId && t.CompletedAt != null)
            .Select(t => new { t.BenchmarkJson, t.RetryCount, t.VerificationMs }).SingleOrDefaultAsync(cancellationToken)
            ?? throw WorkflowReplay.Missing();
        var workflow = ThreadBenchmark.Read(run.BenchmarkJson)?.Workflow;
        if (workflow?.Steps is { Count: > 0 } steps)
            return WorkflowReplay.Simulate(threadId, steps, slots, workflow.SlotLimit, false, workflow.VerificationMs);
        if (run.RetryCount > 0) throw WorkflowReplay.Missing();
        var rows = await db.Threads.Where(t => t.Id == threadId).SelectMany(t => t.Tasks).OrderBy(t => t.Order)
            .Select(t => new { t.TaskKey, t.DependsOn, t.StartedAt, t.CompletedAt, t.Model, t.Status, t.Action, t.Tokens })
            .Take(PlanValidator.MaxTasks + 1).ToListAsync(cancellationToken);
        var tasks = rows.Where(t => !FinalReport.IsFixTask(t.TaskKey)).ToList();
        if (tasks.Count == 0 || tasks.Any(t => t.CompletedAt == null || t.StartedAt == null && t.Status != ThreadTaskStatus.Skipped)) throw WorkflowReplay.Missing();
        var start = tasks.Min(t => t.StartedAt ?? t.CompletedAt)!.Value;
        var reconstructed = tasks.Select(t => new WorkflowStepDto(t.TaskKey, t.DependsOn?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [],
            0, (long)((t.StartedAt ?? t.CompletedAt)!.Value - start).TotalMilliseconds, (long)(t.CompletedAt!.Value - start).TotalMilliseconds, t.Model,
            t.Status == ThreadTaskStatus.Skipped ? "skipped" : t.Action, t.Status.ToString(), t.Tokens, 0, 0, 0, 0)).OrderBy(t => t.StartMs).ToArray();
        return WorkflowReplay.Simulate(threadId, reconstructed, slots, null, true, run.VerificationMs);
    }
}
