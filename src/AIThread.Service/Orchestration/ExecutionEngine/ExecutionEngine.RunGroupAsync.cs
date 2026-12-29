using AIThread.Common.DTOs;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutionEngine
{
    private async Task<TaskResult[]> RunGroupAsync(ScheduledTask[] steps, ExecutionRequest request, ExecutorRoutingSnapshot? snapshot,
        TaskLine columns, ThreadRecorder recorder, ClientProgress progress, CancellationToken token)
    {
        var clock = ThreadBenchmark.Current;
        var head = steps[0];
        head.Started = clock?.Now;
        if (head.Task.IsFileOperation)
        {
            head.Decision = head.Task.Action;
            var file = await RunFileOperationAsync(head.Task, head.Entity, request, columns, recorder, progress, token);
            head.Ended = clock?.Now;
            head.ApplyMs = file.DurationMs;
            return [file];
        }

        var outcomes = new TaskResult[steps.Length];
        PreparedEdit[]? prepared = null;
        for (var i = 0; i < steps.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var step = steps[i];
            step.Started ??= clock?.Now;
            using var timing = new DispatchTiming();
            if (i == 0 && (steps.Length > 1 || step.Task.Transform is not null))
                prepared = await PrepareEditsAsync(steps, request, snapshot, recorder, token);
            outcomes[i] = await RunTaskAsync(step, prepared?[i], request, snapshot, columns, recorder, progress, token);
            step.Ended = clock?.Now;
            step.QueueMs = timing.NodeMs;
            step.BackendMs = timing.BackendMs;
            step.GenerateMs = Math.Max(0, timing.ModelMs - timing.BackendMs);
            step.ApplyMs = timing.ApplyMs;
            step.Overloaded = timing.Pressure || timing.NodeMs + timing.BackendMs > Math.Max(1000, step.GenerateMs / 2);
        }
        return outcomes;
    }
}
