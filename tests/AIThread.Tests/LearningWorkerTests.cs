using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Data.Context;
using AIThread.Service.Background;
using AIThread.Service.CliBackend;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public sealed class LearningWorkerTests
{
    private static readonly TimeSpan TimeoutLimit = TimeSpan.FromSeconds(5);
    private static readonly LearningPolicy Enabled = new("balanced", Background: true);

    // Drive both the worker's idle delay and its in-flight foreground checks without sleeping.
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        private TaskCompletionSource<Action> _nextPass = NextPass();
        private Action? _checkForeground;
        private static TaskCompletionSource<Action> NextPass() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (period == Timeout.InfiniteTimeSpan) _nextPass.SetResult(() => callback(state));
            else _checkForeground = () => callback(state);
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        public void CheckForeground(int minutes = 0)
        {
            _now = _now.AddMinutes(minutes);
            _checkForeground!();
        }

        public async Task TickAsync(int minutes = 0)
        {
            var wake = await _nextPass.Task.WaitAsync(TimeoutLimit);
            _nextPass = NextPass();
            _now = _now.AddMinutes(minutes);
            wake();
            await _nextPass.Task.WaitAsync(TimeoutLimit);
        }
    }

    private sealed class Learner : IBackgroundLearning
    {
        public List<Guid> Probes { get; } = [];
        public List<(Guid Id, bool Background)> Calls { get; } = [];
        public Func<Guid, bool> Ready { get; set; } = _ => true;
        public Func<Guid, CancellationToken, Task>? OnLearn { get; set; }

        public Task<bool> CanLearnAsync(Guid projectId, CancellationToken cancellationToken)
        {
            Probes.Add(projectId);
            return Task.FromResult(Ready(projectId));
        }

        public Task LearnAsync(Guid projectId, LearningPolicy policy, CancellationToken cancellationToken)
        {
            Calls.Add((projectId, CliSlots.IsBackground));
            return OnLearn?.Invoke(projectId, cancellationToken) ?? Task.CompletedTask;
        }
    }

    private sealed class Session(OrchestrationHarness h) : IAsyncDisposable
    {
        public Clock Time { get; } = new();
        public Learner Learner { get; } = new();
        public ILearningPolicyStore Policies { get; } = new LearningPolicyStore(h.Project.Root);
        public IThreadRegistry Threads { get; } = h.Service<IThreadRegistry>();
        public ScanQueue Scans { get; } = new(h.Service<IDbContextFactory<AIThreadDbContext>>(), h.Service<IRepoMemoryService>(),
            TimeProvider.System, NullLogger<ScanQueue>.Instance, h.Project.Root);
        private LearningWorker? _worker;

        public async Task StartAsync()
        {
            _worker = new LearningWorker(h.Service<IDbContextFactory<AIThreadDbContext>>(), Policies, Learner,
                Threads, Scans, Time, NullLogger<LearningWorker>.Instance);
            await _worker.StartAsync(CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            if (_worker is null) return;
            await _worker.StopAsync(CancellationToken.None).WaitAsync(TimeoutLimit);
            _worker.Dispose();
        }
    }

    [Fact]
    public async Task ChecksOnlyOptedInProjectsDuringIdleWindowsAtTheEffectiveInterval()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await using var session = new Session(h);
        await session.StartAsync();
        await session.Time.TickAsync();
        session.Policies.Save(h.ProjectId, Enabled);
        var thread = Guid.NewGuid();
        session.Threads.Register(thread, CancellationToken.None);
        await session.Time.TickAsync();
        session.Threads.Complete(thread);
        var scan = await session.Scans.EnqueueAsync(h.ProjectId, "quick", CancellationToken.None);
        await session.Time.TickAsync();
        Assert.Empty(session.Learner.Probes);
        session.Scans.Stop(scan.Id);
        await session.Time.TickAsync();
        Assert.Equal((h.ProjectId, true), Assert.Single(session.Learner.Calls));
        await session.Time.TickAsync(59);
        Assert.Single(session.Learner.Probes);
        await session.Time.TickAsync(1);
        Assert.Equal(2, session.Learner.Calls.Count);
        session.Policies.Save(h.ProjectId, Enabled with { Background = false });
        await session.Time.TickAsync(60);
        Assert.Equal(2, session.Learner.Probes.Count);
    }

    [Fact]
    public async Task UnavailableCheckoutAndFailedProvidersRetryIndependentlyOfHealthyProjects()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await using var session = new Session(h);
        var offline = await AddProjectAsync(h, "Offline");
        var failed = await AddProjectAsync(h, "Failed");
        session.Policies.Save(null, Enabled);
        session.Learner.Ready = id => id != offline;
        session.Learner.OnLearn = (id, _) => id == failed ? throw new IOException() : Task.CompletedTask;
        await session.StartAsync();
        await session.Time.TickAsync();
        Assert.Contains((h.ProjectId, true), session.Learner.Calls);
        Assert.Contains((failed, true), session.Learner.Calls);
        Assert.DoesNotContain((offline, true), session.Learner.Calls);
        session.Learner.Ready = _ => true;
        session.Learner.OnLearn = null;
        session.Learner.Calls.Clear();
        await session.Time.TickAsync(4);
        Assert.Empty(session.Learner.Calls);
        await session.Time.TickAsync(1);
        Assert.Contains((offline, true), session.Learner.Calls);
        Assert.Contains((failed, true), session.Learner.Calls);
        Assert.DoesNotContain((h.ProjectId, true), session.Learner.Calls);
    }

    [Fact]
    public async Task SlowProviderYieldsAfterItsTimeSliceAndResumesBeforeTheNormalInterval()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await using var session = new Session(h);
        await AddProjectAsync(h, "Other");
        session.Policies.Save(null, Enabled);
        session.Learner.OnLearn = (_, ct) =>
        {
            session.Learner.OnLearn = null;
            session.Time.CheckForeground(minutes: 10);
            return Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };
        await session.StartAsync();
        await session.Time.TickAsync();
        Assert.Equal(2, session.Learner.Calls.Count);
        var interrupted = session.Learner.Calls[0];
        Assert.NotEqual(interrupted, session.Learner.Calls[1]);
        session.Learner.Calls.Clear();
        await session.Time.TickAsync(5);
        Assert.Equal(interrupted, Assert.Single(session.Learner.Calls));
    }

    [Fact]
    public async Task OverrideDisablesInheritedPermissionAndRevocationCancelsAnInFlightCall()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await using var session = new Session(h);
        var other = await AddProjectAsync(h, "Disabled");
        session.Policies.Save(null, Enabled);
        session.Policies.Save(other, new LearningPolicy());
        var interrupted = false;
        session.Learner.OnLearn = async (id, ct) =>
        {
            session.Policies.Save(id, new LearningPolicy());
            session.Time.CheckForeground();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            finally { interrupted = ct.IsCancellationRequested; }
        };
        await session.StartAsync();
        await session.Time.TickAsync();
        Assert.True(interrupted);
        await session.Time.TickAsync(60);
        Assert.Equal(h.ProjectId, Assert.Single(session.Learner.Probes));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForegroundPreemptsLearningAndNextIdleWindowStartsWithAnotherProject(bool manualScan)
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await using var session = new Session(h);
        await AddProjectAsync(h, "Other");
        session.Policies.Save(null, Enabled);
        var thread = Guid.NewGuid();
        session.Learner.OnLearn = async (id, ct) =>
        {
            if (manualScan) await session.Scans.EnqueueAsync(id, "deep", CancellationToken.None);
            else session.Threads.Register(thread, CancellationToken.None);
            session.Time.CheckForeground();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };
        await session.StartAsync();
        await session.Time.TickAsync();
        var interrupted = Assert.Single(session.Learner.Calls);
        if (manualScan)
        {
            var scan = Assert.Single(session.Scans.List());
            Assert.Equal("queued", scan.State);
            session.Scans.Stop(scan.Id);
        }
        else session.Threads.Complete(thread);
        session.Learner.OnLearn = null;
        await session.Time.TickAsync();
        Assert.Equal(3, session.Learner.Calls.Count);
        Assert.NotEqual(interrupted, session.Learner.Calls[1]);
        Assert.Equal(interrupted, session.Learner.Calls[2]);
    }

    private static async Task<Guid> AddProjectAsync(OrchestrationHarness h, string name)
    {
        await using var db = await h.CreateDbAsync();
        var project = new Project { Name = name, RootPath = Path.Combine(h.Project.Root, name) };
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return project.Id;
    }
}
