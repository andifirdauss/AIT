using System.Diagnostics;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutionEngine
{
    public async Task<ExecutionSummary> RunAsync(ExecutionRequest request, ThreadRecorder recorder, ClientProgress progress, CancellationToken cancellationToken)
    {
        var feed = request.Feed ?? ExecutionFeed.Of(request.Plan, request.TaskEntities);
        var benchmark = request.Nested || recorder.Thread.RetryCount != 0 ? null : ThreadBenchmark.Current;
        // One snapshot for every early and final batch. Fixes, restores and manual retries stay on capacity.
        var automatic = optimizer.Automatic;
        var snapshot = request.Nested || recorder.Thread.RetryCount != 0 || recorder.Workflow.UsePlannerForEdits ? null
            : await routing.PrepareAsync(recorder.Thread.ProjectId, request.Executors, request.Settings, automatic, cancellationToken);
        if (snapshot is not null) benchmark?.StartExecutors(snapshot.Scope);
        var results = feed.Seeded.ToDictionary(r => r.TaskKey, StringComparer.OrdinalIgnoreCase);
        foreach (var result in feed.Seeded) recorder.Workflow.Completed(result);
        var order = feed.Seeded.Select(r => r.TaskKey).ToList();
        var completedAt = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<ScheduledTask>();
        var running = new List<(ScheduledTask[] Steps, Task<TaskResult[]> Run)>();
        var criticalEnds = benchmark is null ? null : new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var slotLimit = optimizer.Limit(request.Settings.MaxParallelTasks);
        var window = new DispatchWindow(slotLimit, snapshot?.Mode == ExecutorRoutingMode.Adaptive || automatic);
        benchmark?.ScheduleLimit(slotLimit);
        var occupiedSlots = 0;
        var wall = Stopwatch.StartNew();
        long? slotChangeAt = null;
        long idleTicks = 0, idleTicksThroughLastCompletion = 0;
        Task<bool>? more = feed.Reader.WaitToReadAsync(cancellationToken).AsTask();

        try
        {
            while (true)
            {
                if (more is { IsCompleted: true })
                {
                    var open = await more;
                    var added = false;
                    while (feed.Reader.TryRead(out var batch))
                    {
                        var byKey = batch.Entities.ToDictionary(e => e.TaskKey, StringComparer.OrdinalIgnoreCase);
                        foreach (var task in batch.Tasks)
                        {
                            var kind = snapshot is null || task.IsFileOperation ? null : ExecutorEvidence.Kind(task.File);
                            var evidence = kind is null ? null : ExecutorEvidence.ForTask(snapshot, task, kind);
                            pending.Add(new ScheduledTask(task, byKey[task.Id], batch.Plan, order.Count)
                            {
                                Released = benchmark?.Now, Kind = kind,
                                // Automatic scheduling in capacity mode may change order, never recommend a node.
                                Evidence = snapshot?.Mode == ExecutorRoutingMode.Capacity ? null : evidence,
                                EstimateMs = window.Adaptive && task.Transform is null ? Estimate(evidence, snapshot?.Mode) : null
                            });
                            order.Add(task.Id);
                            added = true;
                        }
                    }
                    if (added) Prioritize(pending);
                    more = open ? feed.Reader.WaitToReadAsync(cancellationToken).AsTask() : null;
                    if (more is { IsCompleted: true }) continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                for (var i = 0; i < running.Count;)
                {
                    var (steps, run) = running[i];
                    if (!run.IsCompleted)
                    {
                        i++;
                        continue;
                    }
                    var outcomes = await run;
                    running.RemoveAt(i);
                    if (!steps[0].Task.IsFileOperation)
                    {
                        UpdateSlotTime();
                        occupiedSlots--;
                        idleTicksThroughLastCompletion = idleTicks;
                        window.Observe(steps.Any(s => s.Overloaded), outcomes.All(r => r.Status == ThreadTaskStatus.Succeeded));
                    }
                    for (var j = 0; j < steps.Length; j++) Complete(steps[j], outcomes[j]);
                }

                var index = -1;
                var freeSlots = window.Limit - occupiedSlots;
                bool? modelAvailable = null;
                List<string>? failed = null;
                for (var i = 0; i < pending.Count; i++)
                {
                    var task = pending[i].Task;
                    // After only requires the earlier task on this file to finish, whatever its result.
                    if (Prerequisites(task).Any(id => !results.ContainsKey(id))) continue;
                    foreach (var dependency in task.DependsOn ?? [])
                        if (results[dependency].Status != ThreadTaskStatus.Succeeded) (failed ??= []).Add(dependency);
                    if (benchmark is not null)
                        pending[i].ReadyAt ??= Math.Max(pending[i].Released ?? 0, Prerequisites(task).Select(id => completedAt.GetValueOrDefault(id)).DefaultIfEmpty().Max());
                    if (failed is null && !task.IsFileOperation)
                    {
                        if (freeSlots <= 0) continue;
                        // Keep scanning for independent local work when all model slots are occupied. A transform
                        // that cannot apply locally still takes the normal node reservation on fallback.
                        if (window.Adaptive && occupiedSlots > 0 && task.Transform is null &&
                            !(modelAvailable ??= HasCapacity(request.Executors))) continue;
                    }
                    index = i;
                    break;
                }
                if (index >= 0)
                {
                    var step = pending[index];
                    pending.RemoveAt(index);
                    var task = step.Task;
                    if (failed is not null)
                    {
                        var ids = string.Join(", ", failed);
                        Complete(step, await SkipAsync(task, step.Entity, Lang.T($"Dependency tidak berhasil: {ids}", $"Dependency did not succeed: {ids}"),
                            recorder));
                    }
                    else
                    {
                        var steps = GroupReady(step, pending, results, benchmark?.Now);
                        if (!task.IsFileOperation)
                        {
                            UpdateSlotTime();
                            occupiedSlots++;
                        }
                        running.Add((steps, RunGroupAsync(steps, request, snapshot, recorder, progress, cancellationToken)));
                    }
                    continue;
                }

                if (running.Count == 0 && more is null)
                {
                    // Unreachable after validation (cycles are rejected), but never spin forever.
                    foreach (var step in pending)
                        Complete(step, await SkipAsync(step.Task, step.Entity, Lang.T("Dependency tidak dapat diselesaikan.", "Dependency cannot be resolved."),
                            recorder));
                    break;
                }

                // Re-evaluate when a slot opens or the planner delivers another batch, whichever is first.
                if (running.Count == 0) await more!;
                else if (running.Count == 1 && more is null) await running[0].Run;
                else
                {
                    var waits = new Task[running.Count + (more is null ? 0 : 1)];
                    for (var i = 0; i < running.Count; i++) waits[i] = running[i].Run;
                    if (more is not null) waits[^1] = more;
                    await Task.WhenAny(waits);
                }
            }
        }
        finally
        {
            // If one task faults or the feed is canceled, do not return while another admitted task can still write.
            if (running.Count > 0)
                await ((Task)Task.WhenAll(running.Select(item => item.Run))).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        wall.Stop();
        if (criticalEnds is { Count: > 0 })
            benchmark!.ExecutionSchedule(criticalEnds.Values.Max(), idleTicksThroughLastCompletion / TimeSpan.TicksPerMillisecond);
        var ordered = order.Select(id => results[id]).ToList();
        return new ExecutionSummary(ordered, wall.ElapsedMilliseconds, ordered.Sum(r => r.DurationMs), ordered.Sum(r => r.Tokens));

        void Complete(ScheduledTask step, TaskResult result)
        {
            results[result.TaskKey] = result;
            if (benchmark is not null)
            {
                var end = completedAt[step.Task.Id] = step.Ended ?? benchmark.Now;
                benchmark.RecordStep(new(step.Task.Id, Prerequisites(step.Task).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    step.ReadyAt ?? end, step.Started ?? end, end, step.Entity.Model,
                    step.Decision ?? "skipped", result.Status.ToString(), result.Tokens, step.QueueMs, step.BackendMs,
                    step.GenerateMs, step.ApplyMs, step.Group, step.Overloaded, step.Released));
            }
            if (criticalEnds is not null)
            {
                long before = 0;
                foreach (var id in Prerequisites(step.Task)) before = Math.Max(before, criticalEnds.GetValueOrDefault(id));
                criticalEnds[result.TaskKey] = before + result.DurationMs;
            }
            recorder.Workflow.Completed(result);
            feed.Report(result);
        }

        // Idle thread-local executor start capacity, from first admission through last completion. Held slots
        // count even while awaiting a node/CLI; file-only work uses none. Waiting outside that window is excluded.
        void UpdateSlotTime()
        {
            if (benchmark is null) return;
            var now = wall.Elapsed.Ticks;
            if (slotChangeAt is { } before) idleTicks += (now - before) * (slotLimit - occupiedSlots);
            slotChangeAt = now;
        }
    }
}
