using System.Diagnostics;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutionEngine
{
    // plan: what the executor sees of the plan (summary and contract), from the batch the task came in.
    private async Task<TaskResult> RunTaskAsync(
        PlanTask task,
        ThreadPlan plan,
        ThreadTask entity,
        ExecutionRequest request,
        ExecutorRoutingSnapshot? snapshot,
        SemaphoreSlim globalGate,
        TaskLine columns,
        ThreadRecorder recorder,
        ClientProgress progress,
        CancellationToken cancellationToken)
    {
        await globalGate.WaitAsync(cancellationToken);
        try
        {
            var kind = snapshot is null ? null : ExecutorEvidence.Kind(task.File);
            var evidence = snapshot?.Kinds.FirstOrDefault(k => k.Kind == kind);
            AiNode node;
            string reason;
            Task<NodeSlot> reservation;
            // Concurrent feeds must see the slot just taken by another dispatch. Never hold this lock while
            // waiting for a busy node, reading the database or talking to the model.
            lock (_dispatch)
            {
                (node, reason) = PickExecutor(request.Executors, snapshot?.Mode, evidence);
                reservation = limiter.AcquireAsync(node, cancellationToken);
            }
            using var slot = await reservation;
            ThreadBenchmark.Current?.Queue(node, slot.Queued);
            if (kind is not null) ThreadBenchmark.Current?.Executing(task.Id, kind);
            if (evidence is not null) LogRouting(recorder, task.Id, snapshot!.Mode, evidence, node, reason);

            var stopwatch = Stopwatch.StartNew();
            await recorder.UpdateTaskAsync(entity, e =>
            {
                e.Status = ThreadTaskStatus.Running;
                e.NodeId = node.Id;
                e.NodeName = node.Name;
                e.Model = node.Model;
                e.StartedAt = DateTime.UtcNow;
                e.FirstStartedAt ??= e.StartedAt;
            });

            var outcome = await executor.ExecuteAsync(new ExecutorJob(
                plan,
                task,
                slot,
                request.Scope,
                request.Settings.ExecutorMaxRetries,
                delta =>
                {
                    recorder.TaskOutput(entity, delta);
                    return Task.CompletedTask;
                },
                async attempt =>
                {
                    if (attempt > 1) recorder.TaskOutputReset(entity, $"\n--- attempt {attempt} ---\n");
                    await recorder.UpdateTaskAsync(entity, e => e.Attempts = attempt);
                },
                request.Journal,
                async change =>
                {
                    await change.ReportAsync($"Executor {task.Id}", recorder, progress, cancellationToken);
                    await recorder.UpdateTaskAsync(entity, e =>
                    {
                        e.NodeId = change.To.Id;
                        e.NodeName = change.To.Name;
                        e.Model = change.To.Model;
                    });
                },
                ChatCompletionRequest.CacheKey(recorder.Thread.Id, "executor"),
                recorder.Thread.Id,
                recorder.Thread.ProjectId) { Lessons = LessonBrief.ForTask(recorder.Lessons, task) }, cancellationToken);

            stopwatch.Stop();
            recorder.TaskOutput(entity, string.Empty, flush: true);
            return await FinishAsync(task, entity, outcome, stopwatch, entity.NodeName, columns, recorder, progress, cancellationToken);
        }
        finally
        {
            globalGate.Release();
        }
    }
}
