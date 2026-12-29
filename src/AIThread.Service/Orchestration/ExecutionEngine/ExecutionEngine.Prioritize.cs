namespace AIThread.Service.Orchestration;

public sealed partial class ExecutionEngine
{
    private static IEnumerable<string> Prerequisites(PlanTask task) => (task.DependsOn ?? []).Concat(task.After ?? []);

    // Fold known successor chains from leaves to roots without recursion. A later batch can only improve the rank
    // of tasks that have not started. The task order used for reports never changes.
    private static void Prioritize(List<ScheduledTask> pending)
    {
        if (pending.Count < 2) return;
        var byId = pending.ToDictionary(step => step.Task.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var step in pending)
        {
            step.Rank = 0;
            step.Successors = 0;
        }
        foreach (var step in pending)
        foreach (var id in Prerequisites(step.Task))
            if (byId.TryGetValue(id, out var parent)) parent.Successors++;

        var leaves = new Queue<ScheduledTask>();
        foreach (var step in pending)
            if (step.Successors == 0) leaves.Enqueue(step);
        while (leaves.TryDequeue(out var step))
        foreach (var id in Prerequisites(step.Task))
        {
            if (!byId.TryGetValue(id, out var parent)) continue;
            parent.Rank = Math.Max(parent.Rank, step.Rank + 1);
            if (--parent.Successors == 0) leaves.Enqueue(parent);
        }
        pending.Sort(static (left, right) => left.Rank == right.Rank ? left.Order.CompareTo(right.Order) : right.Rank.CompareTo(left.Rank));
    }
}
