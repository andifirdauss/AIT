namespace AIThread.Service.Orchestration;

public sealed partial class ExecutionEngine
{
    private static IEnumerable<string> Prerequisites(PlanTask task) => (task.DependsOn ?? []).Concat(task.After ?? []);

    // Fold only pending tasks, never running or seeded work. New batches can extend any remaining branch.
    // Count distinct descendants: two arms of a diamond unblock the shared tail only once.
    private static void Prioritize(List<ScheduledTask> pending)
    {
        if (pending.Count < 2) return;
        var byId = pending.ToDictionary(step => step.Task.Id, StringComparer.OrdinalIgnoreCase);
        long measured = 0;
        var count = 0;
        foreach (var step in pending)
        {
            step.Remaining = 0;
            step.Successors = 0;
            step.Downstream?.Clear();
            if (step.EstimateMs is not { } duration) continue;
            measured += duration;
            count++;
        }
        // Unknown work gets one typical task, not one millisecond. With no estimates this is chain length.
        var unit = count == 0 ? 1 : measured / count;
        foreach (var step in pending)
        foreach (var id in Prerequisites(step.Task))
            if (byId.TryGetValue(id, out var parent)) parent.Successors++;

        var leaves = new Queue<ScheduledTask>();
        foreach (var step in pending)
            if (step.Successors == 0) leaves.Enqueue(step);
        while (leaves.TryDequeue(out var step))
        {
            step.Remaining += step.EstimateMs ?? unit;
            foreach (var id in Prerequisites(step.Task))
            {
                if (!byId.TryGetValue(id, out var parent)) continue;
                parent.Remaining = Math.Max(parent.Remaining, step.Remaining);
                var unlocked = parent.Downstream ??= [];
                unlocked.Add(step.Order);
                if (step.Downstream is not null) unlocked.UnionWith(step.Downstream);
                if (--parent.Successors == 0) leaves.Enqueue(parent);
            }
        }
        pending.Sort(static (left, right) =>
        {
            var path = right.Remaining.CompareTo(left.Remaining);
            if (path != 0) return path;
            var unlocks = (right.Downstream?.Count ?? 0).CompareTo(left.Downstream?.Count ?? 0);
            return unlocks != 0 ? unlocks : left.Order.CompareTo(right.Order);
        });
    }
}
