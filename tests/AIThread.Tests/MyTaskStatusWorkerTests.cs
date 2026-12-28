using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Data.Messaging;
using AIThread.Service.Background;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public sealed class MyTaskStatusWorkerTests
{
    // Each completed reconciliation schedules its next pass; trigger just one at a time without sleeping.
    private sealed class Clock : TimeProvider
    {
        private TaskCompletionSource<Action> _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<Action> Idle => _next.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _next.SetResult(() => callback(state));
            return timer;
        }

        public async Task TickAsync()
        {
            var resume = await Idle;
            _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
            resume();
            await Idle;
        }
    }

    [Fact]
    public async Task Reconciles_only_opted_in_links_including_publish_approval_and_rollback_without_a_browser()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await using var db = await h.CreateDbAsync();
        var clock = new Clock();
        IMyTaskService tasks = new MyTaskService(h.Project.Root, clock);
        var approvals = h.Service<IPendingApprovalStore>();
        var events = h.Service<IEventBus>();
        using var subscription = events.Subscribe(evt => evt.Type == "mytask.status");

        async Task<(ThreadRun Thread, Guid Id)> AddAsync(ThreadStatus status)
        {
            var thread = new ThreadRun { ProjectId = h.ProjectId, Status = status };
            db.Threads.Add(thread);
            var task = await tasks.CreateAsync(new("private notes", ThreadId: thread.Id));
            await tasks.UpdateMetadataAsync(task.Id, new(AutoStatus: new(true)));
            return (thread, task.Id);
        }

        var active = await AddAsync(ThreadStatus.Executing);
        var paused = await AddAsync(ThreadStatus.AwaitingInput);
        var failed = await AddAsync(ThreadStatus.Failed);
        var cancelled = await AddAsync(ThreadStatus.Cancelled);
        var partial = await AddAsync(ThreadStatus.Completed);
        db.ThreadTasks.Add(new ThreadTask { ThreadRunId = partial.Thread.Id, TaskKey = "T1", Status = ThreadTaskStatus.Failed });
        var publish = await AddAsync(ThreadStatus.Completed);
        var manual = await tasks.CreateAsync(new("manual", ThreadId: active.Thread.Id));
        approvals.Ask("session", h.ProjectId, publish.Thread.Id, new([new(ApprovalKind.Push, "repo|origin/main")], "Publish"),
            new(true, true, "Publish", []), [publish.Thread.Id]);
        await db.SaveChangesAsync();

        using var worker = new MyTaskStatusWorker(tasks, h.Service<IDbContextFactory<AIThreadDbContext>>(), approvals,
            events, clock, NullLogger<MyTaskStatusWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await clock.Idle;
            Assert.Equal(MyTaskStatus.InProgress, (await tasks.GetAsync(active.Id))!.Status);
            Assert.Equal(MyTaskStatus.New, (await tasks.GetAsync(manual.Id))!.Status);
            foreach (var task in new[] { paused, failed, cancelled, partial, publish })
                Assert.Equal(MyTaskStatus.Waiting, (await tasks.GetAsync(task.Id))!.Status);
            Assert.True(subscription.Reader.TryRead(out var notification));
            Assert.NotNull(notification);
            Assert.Null(notification.Data);
            Assert.Null(notification.ThreadId);
            await clock.TickAsync();
            Assert.False(subscription.Reader.TryRead(out _));

            approvals.TakeThread(approvals.Find(publish.Thread.Id)!);
            await tasks.UpdateMetadataAsync(manual.Id, new(AutoStatus: new(true)));
            await clock.TickAsync();
            var completed = await tasks.GetAsync(publish.Id);
            Assert.NotNull(completed);
            Assert.Equal(MyTaskStatus.Done, completed.Status);
            Assert.NotNull(completed.CompletedAtUtc);
            Assert.Equal(MyTaskStatus.InProgress, (await tasks.GetAsync(manual.Id))!.Status);

            publish.Thread.Status = ThreadStatus.RolledBack;
            await db.SaveChangesAsync();
            await clock.TickAsync();
            var rolledBack = await tasks.GetAsync(publish.Id);
            Assert.NotNull(rolledBack);
            Assert.Equal(MyTaskStatus.New, rolledBack.Status);
            Assert.Null(rolledBack.CompletedAtUtc);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }
}
