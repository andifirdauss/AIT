using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Verification;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AIThread.Tests.ThreadOrchestratorTests;
using static AIThread.Tests.UnitTestCatalogTests;

namespace AIThread.Tests;

public class ExecutorRoutingTests
{
    private const string Approved = """{"approved":true,"issues":[]}""";

    [Theory]
    [InlineData("Capacity", "ready", "default")]
    [InlineData("Recommendation", "ready", "default")]
    [InlineData("Adaptive", "ready", "specialist")]
    [InlineData("Adaptive", "full", "default")]
    [InlineData("Adaptive", "paused", "default")]
    [InlineData("Adaptive", "degraded", "default")]
    public async Task Only_adaptive_dispatches_to_the_leader_and_only_when_usable(string mode, string availability, string expected)
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddNodeAsync(NodeRole.Planner, "planner");
        var regular = await h.AddNodeAsync(NodeRole.Executor, "default", priority: 1);
        var best = await h.AddNodeAsync(NodeRole.Executor, "specialist");
        var service = h.Service<IExecutorRouting>();
        var report = await service.GetAsync(h.ProjectId);
        await SeedAsync(h, report, regular, 0);
        await SeedAsync(h, report, best, report.MinimumSamples);
        await service.SetModeAsync(mode);
        var slots = new List<NodeSlot>();
        try
        {
            if (availability == "full")
                for (var i = 0; i < best.MaxConcurrency; i++)
                    slots.Add(await h.Service<INodeConcurrencyLimiter>().AcquireAsync(best, default));
            if (availability is "paused" or "degraded")
                await Assert.ThrowsAsync<NineRouterException>(() => h.Service<IModelHealth>().ExecuteAsync(best.Model, false,
                    () => throw new NineRouterException("unavailable", availability == "paused" ? 429 : 503), default));
            var snapshot = (await service.GetAsync()).Snapshot;
            Assert.Equal(mode, snapshot.Mode);
            var backend = Assert.Single(snapshot.Kinds, k => k.Kind == "backend");
            Assert.Equal(best.Id, backend.RecommendedNodeId);
            var leader = Assert.Single(backend.Models, m => m.NodeId == best.Id);
            Assert.Equal(availability switch { "full" => "full", "ready" => null, _ => "health" }, leader.Unavailable);
            Assert.Null(Assert.Single(snapshot.Kinds, k => k.Kind == "frontend").RecommendedNodeId);

            h.Project.Write(GreeterFile, Greeter);
            h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan
            {
                Summary = "Greeting", Tasks = [Step("T1", GreeterFile, "Return Halo")]
            })).OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var (result, _) = await h.RunAsync("Change the greeting", cancellationToken: timeout.Token);
            Assert.Equal(ThreadStatus.Completed, result.Status);
            Assert.Equal(expected, Assert.Single(h.Router.CallsTo(ScriptedAgent.Executor)).Model);
            var task = Assert.Single((await ReadEvidenceAsync(h, result.ThreadId)).Tasks);
            Assert.Equal(expected, task.Model);
            Assert.Null(task.FirstPass); // No reviewer, build, app test or unit test.
        }
        finally
        {
            foreach (var slot in slots) slot.Dispose();
        }
    }

    [Fact]
    public async Task Only_the_answering_backup_gets_the_verdict_and_it_does_not_become_an_active_candidate()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddNodeAsync(NodeRole.Planner, "planner");
        var backup = await h.AddNodeAsync(NodeRole.Executor, "backup", isActive: false);
        await h.AddNodeAsync(NodeRole.Executor, "primary", fallbackNodeId: backup.Id);
        await h.AddNodeAsync(NodeRole.Reviewer, "reviewer");
        h.Project.Write(GreeterFile, Greeter);
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan
        {
            Summary = "Greeting", Tasks = [Step("T1", GreeterFile, "Return Halo")]
        })).OnExecutor(GreeterFile, _ => throw new NineRouterException("Unavailable", 429))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"))
            .On(ScriptedAgent.Reviewer, ScriptedRouter.Text(Approved));
        var (result, _) = await h.RunAsync("Change the greeting");
        var task = Assert.Single((await ReadEvidenceAsync(h, result.ThreadId)).Tasks);
        Assert.Equal((backup.Id, "backup", "backend"), (task.NodeId, task.Model, task.Kind));
        Assert.True(task.FirstPass);
        var kind = Assert.Single((await h.Service<IExecutorRouting>().GetAsync()).Snapshot.Kinds, k => k.Kind == "backend");
        Assert.Null(kind.RecommendedNodeId);
        Assert.Equal(0, Assert.Single(kind.Models, m => m.Model == "primary").Checked);
        Assert.Equal("backup", Assert.Single(kind.Models, m => m.Checked == 1).Unavailable);
    }

    [Fact]
    public async Task A_corrected_edit_is_not_a_fresh_win_even_if_the_reviewer_approves()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddNodeAsync(NodeRole.Planner, "planner");
        await h.AddNodeAsync(NodeRole.Executor, "primary");
        await h.AddNodeAsync(NodeRole.Reviewer, "reviewer");
        h.Project.Write(GreeterFile, Greeter);
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan
        {
            Summary = "Greeting", Tasks = [Step("T1", GreeterFile, "Return Halo")]
        })).OnExecutor(GreeterFile, ScriptedRouter.Text("Invalid edit"))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"))
            .On(ScriptedAgent.Reviewer, ScriptedRouter.Text(Approved));
        var (result, _) = await h.RunAsync("Change the greeting");
        var task = Assert.Single((await ReadEvidenceAsync(h, result.ThreadId)).Tasks);
        Assert.True(task.Corrected);
        Assert.Null(task.FirstPass);
        Assert.Contains(HalloLine, h.ReadFile(GreeterFile));
    }

    [Fact]
    public async Task Joint_approval_is_not_a_file_verdict_and_a_fix_does_not_erase_the_original_issue()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddStandardNodesAsync();
        await h.AddNodeAsync(NodeRole.Reviewer, "reviewer");
        h.Project.Write(GreeterFile, Greeter);
        const string css = "wwwroot/theme.css";
        const string sql = "db/lookup.sql";
        const string test = "specs/hello.spec.ts";
        var router = h.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.CommitTasks, new
        {
            summary = "Greeting and style", tasks = new[] { Step("T1", GreeterFile, "Return Halo!") }
        })).On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
        {
            Summary = "Greeting and style", Tasks = [Step("T2", css, "Style", "create"), Step("T3", sql, "Query", "create"), Step("T4", test, "Check", "create")]
        })).OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"))
            .OnExecutor(css, ScriptedRouter.Create("body { margin: 0; }", "Styled"))
            .OnExecutor(sql, ScriptedRouter.Create("SELECT name FROM People;", "Query"))
            .OnExecutor(test, ScriptedRouter.Create("expect(hello()).toBe('Halo!');", "Check"))
            .On(ScriptedAgent.Reviewer, ScriptedRouter.Text("""{"approved":false,"issues":[{"file":"src/Greeter.cs","problem":"Missing punctuation","fix":"Add !"}]}"""))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HalloLine, HalloLine.Replace("Halo", "Halo!"), "Fixed"))
            .On(ScriptedAgent.Reviewer, ScriptedRouter.Text(Approved))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Finished"));
        var (result, _) = await h.RunAsync("Change the greeting and style");
        var samples = (await ReadEvidenceAsync(h, result.ThreadId)).Tasks;
        Assert.Equal(["backend", "frontend", "sql", "tests"], samples.Select(t => t.Kind));
        Assert.False(Assert.Single(samples, t => t.TaskKey == "T1").FirstPass);
        Assert.All(samples.Where(t => t.TaskKey != "T1"), task => Assert.Null(task.FirstPass));
        Assert.Contains("Halo!", h.ReadFile(GreeterFile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_pass_in_a_multi_file_run_only_counts_for_the_single_target_of_an_unchanged_test(bool shared)
    {
        await using var h = await OrchestrationHarness.CreateAsync(configureServices: services => services.AddSingleton<ITestRunner>(new GreetingRunner()));
        await h.AddStandardNodesAsync();
        var project = await PrepareAsync(h);
        h.Project.Write(GreeterFile, Greeter);
        const string method = "Save_WithName_IsAccepted";
        await h.Service<IUnitTestCatalog>().AddAsync(project.Key,
        [
            new UnitTestCase
            {
                Title = "User accepts names", Framework = TestSuite.XUnit, TestProject = TestProject,
                TestFile = TestFile, ClassName = "Shop.Tests.UserTests", MethodName = method,
                Selector = $"Shop.Tests.UserTests.{method}", TargetFiles = shared ? $"{UserFile}\n{GreeterFile}" : UserFile
            }
        ], default);
        var user = h.ReadFile(UserFile).Trim();
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan
        {
            Summary = "Validation and greeting", Tasks = [Step("T1", UserFile, "Reject whitespace"), Step("T2", GreeterFile, "Return Halo")]
        })).OnExecutor(UserFile, ScriptedRouter.Edit(user, user.Replace("name.Length", "name.Trim().Length"), "Updated"))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Finished"));
        var (result, _) = await h.RunAsync("Update validation and the greeting");
        var samples = (await ReadEvidenceAsync(h, result.ThreadId)).Tasks;
        var target = Assert.Single(samples, t => t.TaskKey == "T1");
        if (shared) Assert.Null(target.FirstPass);
        else Assert.True(target.FirstPass);
        Assert.Null(Assert.Single(samples, t => t.TaskKey == "T2").FirstPass);
    }

    [Fact]
    public async Task Retries_rollbacks_old_runs_and_another_project_cannot_tip_a_sparse_comparison()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var a = await h.AddNodeAsync(NodeRole.Executor, "a");
        var b = await h.AddNodeAsync(NodeRole.Executor, "b");
        var routing = h.Service<IExecutorRouting>();
        var report = await routing.GetAsync(h.ProjectId);
        await SeedAsync(h, report, a, 0);
        await SeedAsync(h, report, b, report.MinimumSamples, count: report.MinimumSamples - 1);
        await using (var db = await h.CreateDbAsync())
        {
            var other = new Project { Name = "Other", RootPath = Path.Combine(h.Project.Root, "other") };
            db.Projects.Add(other);
            var retried = Sample(report, b, true);
            retried.RetryCount = 1;
            var rolledBack = Sample(report, b, true);
            rolledBack.RolledBackAt = DateTime.UtcNow;
            var stale = Sample(report, b, true);
            stale.CreatedAt = DateTime.UtcNow.AddDays(-report.Days - 1);
            var elsewhere = Sample(report, b, true);
            elsewhere.ProjectId = other.Id;
            var legacy = Sample(report, b, true);
            legacy.BenchmarkJson = "{\"Tasks\":1,\"FirstPass\":true,\"AnswerMs\":50,\"Usage\":[]}";
            db.Threads.AddRange(retried, rolledBack, stale, elsewhere, legacy);
            await db.SaveChangesAsync();
        }
        var sparse = Assert.Single((await routing.GetAsync(h.ProjectId)).Snapshot.Kinds, k => k.Kind == "backend");
        Assert.Equal("sparse", sparse.Reason);
        Assert.Null(sparse.RecommendedNodeId);
        Assert.Equal(report.MinimumSamples - 1, Assert.Single(sparse.Models, m => m.NodeId == b.Id).Compared);
        await SeedAsync(h, report, b, 1, count: 1);
        Assert.Equal(b.Id, Assert.Single((await routing.GetAsync(h.ProjectId)).Snapshot.Kinds, k => k.Kind == "backend").RecommendedNodeId);
        await using (var db = await h.CreateDbAsync())
        {
            (await db.Nodes.SingleAsync(n => n.Id == b.Id)).SystemPrompt = "Changed instructions";
            await db.SaveChangesAsync();
        }
        Assert.Null(Assert.Single((await routing.GetAsync(h.ProjectId)).Snapshot.Kinds, k => k.Kind == "backend").RecommendedNodeId);
        await Assert.ThrowsAsync<AppValidationException>(() => routing.SetModeAsync("always"));
    }

    [Fact]
    public async Task Small_leads_with_overlapping_intervals_and_different_checks_do_not_change_routing()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var a = await h.AddNodeAsync(NodeRole.Executor, "a");
        var b = await h.AddNodeAsync(NodeRole.Executor, "b");
        var routing = h.Service<IExecutorRouting>();
        var report = await routing.GetAsync();
        await SeedAsync(h, report, a, report.MinimumSamples);
        await SeedAsync(h, report, b, 0, check: "build:other");
        Assert.Equal("sparse", Assert.Single((await routing.GetAsync()).Snapshot.Kinds, k => k.Kind == "backend").Reason);
        await SeedAsync(h, report, b, report.MinimumSamples - 2);
        var row = Assert.Single((await routing.GetAsync()).Snapshot.Kinds, k => k.Kind == "backend");
        Assert.Null(row.RecommendedNodeId);
        Assert.Equal("uncertain", row.Reason);
    }

    [Fact]
    public async Task Repeated_edits_in_one_thread_cannot_outvote_independent_checks_and_conflicting_winners_abstain()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var a = await h.AddNodeAsync(NodeRole.Executor, "a");
        var b = await h.AddNodeAsync(NodeRole.Executor, "b");
        var routing = h.Service<IExecutorRouting>();
        var report = await routing.GetAsync();
        await SeedAsync(h, report, a, 0, check: "target:unit");
        await using (var db = await h.CreateDbAsync())
        {
            var batch = Sample(report, b, true);
            var tasks = Enumerable.Range(1, report.MinimumSamples).Select(i =>
                new ExecutorTaskSampleDto($"T{i}", b.Id, b.Model, "backend", false, true, "target:unit")).ToList();
            batch.BenchmarkJson = JsonSerializer.Serialize(new ThreadBenchmarkDto("other", "configuration", null, true, 0,
                tasks.Count, tasks.Count, 100, 5, 10, 0, 0, [], new ExecutorEvidenceDto(report.Snapshot.Scope, tasks)));
            db.Threads.Add(batch);
            await db.SaveChangesAsync();
        }
        var sparse = Assert.Single((await routing.GetAsync()).Snapshot.Kinds, k => k.Kind == "backend");
        Assert.Null(sparse.RecommendedNodeId);
        var repeated = Assert.Single(sparse.Models, m => m.NodeId == b.Id);
        Assert.Equal((report.MinimumSamples, 1), (repeated.Checked, repeated.Compared));
        await SeedAsync(h, report, b, report.MinimumSamples, check: "target:unit");
        await SeedAsync(h, report, a, report.MinimumSamples);
        await SeedAsync(h, report, b, 0);
        var conflict = Assert.Single((await routing.GetAsync()).Snapshot.Kinds, k => k.Kind == "backend");
        Assert.Null(conflict.RecommendedNodeId);
        Assert.Equal("conflict", conflict.Reason);
    }

    [Theory]
    [InlineData("Adaptive", 8, "faster")]
    [InlineData("Adaptive", 7, "regular")]
    [InlineData("Recommendation", 8, "regular")]
    public async Task Measured_finish_only_wins_with_enough_comparable_threads_in_adaptive_mode(string mode, int samples, string expected)
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddNodeAsync(NodeRole.Planner, "planner");
        var regular = await h.AddNodeAsync(NodeRole.Executor, "regular", priority: 1);
        var faster = await h.AddNodeAsync(NodeRole.Executor, "faster");
        var routing = h.Service<IExecutorRouting>();
        var report = await routing.GetAsync(h.ProjectId);
        await SeedAsync(h, report, regular, report.MinimumSamples, durationMs: 2_000);
        await SeedAsync(h, report, faster, samples, count: samples, durationMs: 750);
        await routing.SetModeAsync(mode);

        h.Project.Write(GreeterFile, Greeter);
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan { Summary = "Greeting", Tasks = [Step("T1", GreeterFile, "Return Halo")] }))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"));
        var (result, _) = await h.RunAsync("Change the greeting");
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal(expected, Assert.Single(h.Router.CallsTo(ScriptedAgent.Executor)).Model);
    }

    private static async Task<ExecutorEvidenceDto> ReadEvidenceAsync(OrchestrationHarness h, Guid threadId)
    {
        var thread = await h.LoadThreadAsync(threadId);
        Assert.Equal(ThreadStatus.Completed, thread.Status);
        return Assert.IsType<ExecutorEvidenceDto>(JsonSerializer.Deserialize<ThreadBenchmarkDto>(thread.BenchmarkJson!)!.ExecutorEvidence);
    }

    private static async Task SeedAsync(OrchestrationHarness h, ExecutorRoutingReportDto report, AiNode node, int wins,
        int? count = null, string check = "review:common", long? durationMs = null)
    {
        await using var db = await h.CreateDbAsync();
        for (var i = 0; i < (count ?? report.MinimumSamples); i++) db.Threads.Add(Sample(report, node, i < wins, check, durationMs));
        await db.SaveChangesAsync();
    }

    private static ThreadRun Sample(ExecutorRoutingReportDto report, AiNode node, bool passed, string check = "review:common", long? durationMs = null) => new()
    {
        ProjectId = report.ProjectId, Status = ThreadStatus.Completed, CompletedAt = DateTime.UtcNow, PlanJson = "{}",
        BenchmarkJson = JsonSerializer.Serialize(new ThreadBenchmarkDto("singleEdit", "configuration", null, passed, 0, 1, 1, 100, 5, 10, 0, 0, [],
            new ExecutorEvidenceDto(report.Snapshot.Scope, [new ExecutorTaskSampleDto("T1", node.Id, node.Model, "backend", false, passed, check, durationMs, PlanTask.Edit)])))
    };

    private sealed class GreetingRunner : ITestRunner
    {
        public Task<TestRunResult> RunAsync(TestSuite suite, IReadOnlyList<TestTarget>? targets, TimeSpan timeout, CancellationToken cancellationToken)
        {
            var command = TestCommandResolver.Command(suite, targets, Path.Combine(suite.Root, "report.trx"));
            var outcomes = targets!.Select(t => new TestCaseOutcome(t.ClassName, t.MethodName, null, UnitTestResult.Passed, 1, null)).ToList();
            return Task.FromResult(new TestRunResult(command, false, 0, outcomes, "", 2));
        }
    }
}
