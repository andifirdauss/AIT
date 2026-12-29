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
        ScheduledTask step,
        PreparedEdit? prepared,
        ExecutionRequest request,
        ExecutorRoutingSnapshot? snapshot,
        TaskLine columns,
        ThreadRecorder recorder,
        ClientProgress progress,
        CancellationToken cancellationToken)
    {
        var (task, entity, plan, _) = step;
        var benchmark = ThreadBenchmark.Current;
        var kind = snapshot is null ? null : ExecutorEvidence.Kind(task.File);
        var evidence = ExecutorEvidence.ForTask(snapshot, task, kind);
        AiNode node;
        string reason;
        Task<NodeSlot> reservation;
        // Concurrent feeds must see the slot just taken by another dispatch. Never hold this lock while
        // waiting for a busy node, reading the database or talking to the model.
        lock (_dispatch)
        {
            if (prepared?.Node is { } grouped) (node, reason) = (grouped, "composite");
            else (node, reason) = PickExecutor(request.Executors, snapshot?.Mode, evidence, task.IsCreate ? PlanTask.Create : PlanTask.Edit);
            reservation = prepared?.Reply is null ? limiter.AcquireAsync(node, cancellationToken) : Task.FromResult(new NodeSlot(node));
        }
        using var slot = await reservation;
        if (DispatchTiming.Current is { } timing) timing.NodeMs += (long)slot.Queued.TotalMilliseconds;
        if (!request.Nested && recorder.Thread.RetryCount == 0) benchmark?.ExecutionStarted();
        benchmark?.Queue(node, slot.Queued);
        if (kind is not null) benchmark?.Executing(task.Id, kind);
        if (evidence is not null && prepared?.Reply is null) LogRouting(recorder, task.Id, snapshot!.Mode, evidence, node, reason);

        var switched = false;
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

        var job = new ExecutorJob(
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
                switched = true;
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
            recorder.Thread.ProjectId)
        {
            PreparedReply = prepared?.Reply,
            PreparedState = prepared?.State,
            Lessons = LessonBrief.ForTask(recorder.Lessons, task),
            Workflow = recorder.Workflow,
            DependencyContext = recorder.Workflow.DependencyBrief(task.DependsOn)
        };
        var outcome = await executor.ExecuteAsync(job, cancellationToken);
        step.Decision = job.UsedPreparedReply ? prepared!.Node is null ? "transform" : "composite"
            : switched || prepared is not null ? "fallback" : snapshot?.Mode == ExecutorRoutingMode.Recommendation ? "capacity" : reason;
        if (step.Decision == "transform")
            await recorder.UpdateTaskAsync(entity, e => { e.NodeId = null; e.NodeName = null; e.Model = null; });
        if (prepared is { Tokens: > 0 }) outcome = outcome with { Tokens = outcome.Tokens + prepared.Tokens };
        stopwatch.Stop();
        if (kind is not null && outcome.Success && !switched && !job.UsedPreparedReply)
            benchmark?.ExecutorFinished(task.Id, node.Id, task.IsCreate ? PlanTask.Create : PlanTask.Edit, stopwatch.ElapsedMilliseconds);
        recorder.TaskOutput(entity, string.Empty, flush: true);
        return await FinishAsync(task, entity, outcome, stopwatch, entity.NodeName, columns, recorder, progress, cancellationToken);
    }
}
