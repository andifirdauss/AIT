using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Data.Messaging;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

// Persists thread/task state and mirrors every change to the SSE bus. Writes use CancellationToken.None
// on purpose: a cancelled thread must still record that it was cancelled.
public sealed class ThreadRecorder(
    IDbContextFactory<AIThreadDbContext> dbFactory,
    IEventBus eventBus,
    IActivityLogService activityLog,
    ThreadRun thread,
    IThreadRegistry? registry = null)
{
    private readonly ProgressState _progress = registry?.Progress(thread.Id) ?? new();
    private readonly SemaphoreSlim _threadLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, OutputBuffer> _outputBuffers = new();

    public ThreadRun Thread => thread;
    internal TeamSession? Team { get; set; }
    internal WorkflowContext Workflow { get; } = new(thread.ProjectId, thread.Source, thread.SessionId, thread.GitBranch, thread.GitBaseCommit);

    // Filled once, before the Planner can release an early batch. Shared read-only by the thread's executors.
    internal IReadOnlyList<MemoryItemDto> Lessons { get; set; } = [];

    // Filled by the planner's tool calls; a resumed thread continues the log of the run before its question.
    public InvestigationLog Investigation { get; } = InvestigationLog.FromJson(thread.InvestigationJson) ?? new();

    public async Task UpdateThreadAsync(Action<ThreadRun> mutate)
    {
        await _threadLock.WaitAsync();
        try
        {
            var previous = thread.Status;
            mutate(thread);
            thread.UpdatedAt = DateTime.UtcNow;
            if (previous != thread.Status)
                _progress.Transition(thread, previous, thread.UpdatedAt.Value);
            await using var db = await dbFactory.CreateDbContextAsync();
            db.Threads.Update(thread);
            await db.SaveChangesAsync();
        }
        finally
        {
            _threadLock.Release();
        }

        eventBus.Publish(AppEvent.Create(AppEventTypes.ThreadUpdated, new
        {
            thread.Id,
            thread.Status,
            thread.PlanSummary,
            thread.TotalMs,
            thread.Error
        }, thread.Id));
    }

    // firstOrder: fix tasks of the verification stage continue after the planned ones.
    public async Task<IReadOnlyList<ThreadTask>> CreateTasksAsync(ThreadPlan plan, int firstOrder = 1)
    {
        // Verification and restore tasks may introduce new paths after the plan. They do not pause the verifier.
        if (Team is { } session && (firstOrder < 0 || plan.Tasks.Any(t => FinalReport.IsFixTask(t.Id))))
            await session.WarnAdditionalAsync(plan.Tasks);
        var tasks = plan.Tasks.Select((t, i) => new ThreadTask
        {
            ThreadRunId = thread.Id,
            TaskKey = Truncate(t.Id, 20),
            Order = firstOrder + i,
            Title = Truncate(t.Title, 300),
            FilePath = Truncate(t.File, 800),
            Action = t.Action,
            TargetPath = t.To is null ? null : Truncate(t.To, 800),
            Instruction = t.Instruction,
            DependsOn = t.DependsOn is { Count: > 0 } deps ? Truncate(string.Join(",", deps), 300) : null,
            Status = ThreadTaskStatus.Pending
        }).ToList();

        await using var db = await dbFactory.CreateDbContextAsync();
        db.ThreadTasks.AddRange(tasks);
        await db.SaveChangesAsync();

        foreach (var task in tasks) PublishTask(task);
        return tasks;
    }

    public async Task UpdateTaskAsync(ThreadTask task, Action<ThreadTask> mutate)
    {
        lock (task) mutate(task);
        task.UpdatedAt = DateTime.UtcNow;

        await using var db = await dbFactory.CreateDbContextAsync();
        db.ThreadTasks.Update(task);
        await db.SaveChangesAsync();
        PublishTask(task);
    }

    // Live model output for the task panel, batched to keep the event stream light.
    public void TaskOutput(ThreadTask task, string delta, bool flush = false)
    {
        var buffer = _outputBuffers.GetOrAdd(task.Id, _ => new OutputBuffer());
        string? chunk;
        lock (buffer)
        {
            buffer.Text.Append(delta);
            var due = flush || buffer.Text.Length >= 200 || buffer.SinceFlush.ElapsedMilliseconds >= 300;
            if (!due || buffer.Text.Length == 0) return;
            chunk = buffer.Text.ToString();
            buffer.Text.Clear();
            buffer.SinceFlush.Restart();
        }

        if (_progress.Touch() is { } activity)
            eventBus.Publish(AppEvent.Create(AppEventTypes.ThreadProgress, activity, thread.Id));
        eventBus.Publish(AppEvent.Create(AppEventTypes.TaskOutput, new { taskId = task.Id, taskKey = task.TaskKey, text = chunk }, thread.Id));
    }

    public void TaskOutputReset(ThreadTask task, string header) =>
        eventBus.Publish(AppEvent.Create(AppEventTypes.TaskOutput, new { taskId = task.Id, taskKey = task.TaskKey, text = header, reset = true }, thread.Id));

    internal void Activity(string text, string? detail = null, bool urgent = false)
    {
        if (_progress.Update(text, detail, urgent) is { } activity)
            eventBus.Publish(AppEvent.Create(AppEventTypes.ThreadProgress, activity, thread.Id));
    }

    internal void PlannerActivity(string text) => Activity(text, Investigation.ProgressDetail());

    public void PlannerActivity(string tool, string detail) =>
        eventBus.Publish(AppEvent.Create(AppEventTypes.ThreadOutput, new { kind = "planner.tool", tool, detail }, thread.Id));

    internal void TesterActivity(string tool, string detail) =>
        eventBus.Publish(AppEvent.Create(AppEventTypes.ThreadOutput, new { kind = "tester.tool", tool, detail }, thread.Id));

    public void Log(ActivityLevel level, string message) =>
        activityLog.Write(level, "thread", message, thread.Id, thread.ProjectId);

    private void PublishTask(ThreadTask task)
    {
        _progress.Touch();
        eventBus.Publish(AppEvent.Create(AppEventTypes.TaskUpdated, ThreadService.ToTaskDto(task), thread.Id));
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private sealed class OutputBuffer
    {
        public StringBuilder Text { get; } = new();
        public Stopwatch SinceFlush { get; } = Stopwatch.StartNew();
    }
}
