using AIThread.Common.Enums;
using AIThread.Data.Context;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    private static async Task AddProfilesAsync(AIThreadDbContext db, List<Sample> samples, CancellationToken cancellationToken)
    {
        // Fetch only matching configurations, in one query. Instruction text, diffs and task results stay in the DB.
        var ids = samples.Select(s => s.Thread).Distinct().ToArray();
        var tasks = db.ThreadTasks.AsNoTracking().Where(t => ids.Contains(t.ThreadRunId))
            .Select(t => new
            {
                t.ThreadRunId, t.TaskKey, t.FilePath, t.Action, Length = t.Instruction.Length, Dependent = t.DependsOn != null && t.DependsOn != "",
                t.NodeId, t.Model, t.Status, t.Tokens
            }).AsAsyncEnumerable();
        var index = new Dictionary<(Guid, string), int>();
        for (var i = 0; i < samples.Count; i++) index[(samples[i].Thread, samples[i].Task.TaskKey)] = i;
        await foreach (var task in tasks.WithCancellation(cancellationToken))
        {
            if (!index.TryGetValue((task.ThreadRunId, task.TaskKey), out var i) || string.IsNullOrWhiteSpace(task.FilePath)
                || task.Action is not (PlanTask.Edit or PlanTask.Create)) continue;
            var sample = samples[i];
            var profile = ExecutorEvidence.Profile(task.FilePath, task.Action, task.Length, task.Dependent);
            // Benchmark owns attribution: an edit may have switched nodes. Only ExecutorFinished records an
            // unswitched duration. Never attribute the final node's token bill to the original answer.
            var measured = sample.Task.DurationMs is > 0 && sample.Task.Action == task.Action && task.NodeId == sample.Task.NodeId
                && task.Model == sample.Task.Model && task.Status == ThreadTaskStatus.Succeeded;
            samples[i] = sample with
            {
                Profile = profile,
                Tokens = measured && task.Tokens > 0 ? task.Tokens : null,
                Task = measured || sample.Task.DurationMs is null ? sample.Task : sample.Task with { DurationMs = null }
            };
        }
    }
}
