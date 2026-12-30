using AIThread.Common.Enums;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutionEngine
{
    private static ScheduledTask[] GroupReady(ScheduledTask head, List<ScheduledTask> pending,
        IReadOnlyDictionary<string, TaskResult> results, long? now)
    {
        static bool Eligible(PlanTask task) => !task.IsFileOperation && task.Transform is null && task.Context is not { Count: > 0 }
            && task.Focus is not { Count: > 0 } && task.Instruction.Length <= 1500 && task.After is not { Count: > 0 };
        if (string.IsNullOrWhiteSpace(head.Task.Batch) || !Eligible(head.Task)) return [head];

        var limit = head.Plan.Direct ? DirectEdit.MaxFiles : 3;
        var group = new List<ScheduledTask>(Math.Min(limit, pending.Count + 1)) { head };
        for (var i = 0; i < pending.Count && group.Count < limit; i++)
        {
            var next = pending[i];
            if (next.Plan != head.Plan || next.Task.Batch != head.Task.Batch || !Eligible(next.Task)
                || group.Any(s => string.Equals(s.Task.File, next.Task.File, StringComparison.OrdinalIgnoreCase))
                || next.Task.DependsOn?.Any(id => !results.TryGetValue(id, out var r) || r.Status != ThreadTaskStatus.Succeeded) == true) continue;
            next.ReadyAt ??= now;
            group.Add(next);
            pending.RemoveAt(i--);
        }
        return group.ToArray();
    }
}
