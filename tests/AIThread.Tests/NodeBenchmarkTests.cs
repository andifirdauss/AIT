using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;

namespace AIThread.Tests;

public class NodeBenchmarkTests
{
    private static AiNode Node(NodeRole role, string model) => new() { Name = role.ToString(), Role = role, Model = model };

    // Every model and context size the steps need is measured with the times given for that model.
    private static NodeBenchmarkDto Report(IReadOnlyList<BenchmarkStep> steps, params (string Model, long[] Times)[] models) =>
        NodeBenchmarkReport.Build(steps,
            steps.Select(s => (s.Node.Model, s.ContextTokens)).Distinct()
                .Select(k => new ModelMeasurement(k.Model, k.ContextTokens, models.Single(m => m.Model == k.Model).Times, 0, null)).ToList(), 3);

    [Fact]
    public void Steps_follow_one_small_change()
    {
        var (planner, tools, executor, reviewer, wrapper) = (Node(NodeRole.Planner, "p"), Node(NodeRole.ToolsNode, "t"), Node(NodeRole.Executor, "e"), Node(NodeRole.Reviewer, "r"), Node(NodeRole.Wrapper, "w"));

        var skipped = NodeBenchmarkReport.Steps(planner, tools, executor, reviewer, wrapper, wrapperSkipMaxTasks: 2);
        Assert.Equal([(NodeRole.Planner, 2), (NodeRole.ToolsNode, 3), (NodeRole.Executor, 1), (NodeRole.Reviewer, 1)], skipped.Select(s => (s.Node.Role, s.Calls)));

        var always = NodeBenchmarkReport.Steps(planner, null, executor, null, wrapper, wrapperSkipMaxTasks: 0);
        Assert.Equal([NodeRole.Planner, NodeRole.Executor, NodeRole.Wrapper], always.Select(s => s.Node.Role));
    }

    [Fact]
    public void The_largest_estimate_is_the_bottleneck_and_the_tip_names_a_faster_model()
    {
        using var _ = Lang.Use("en");
        var steps = NodeBenchmarkReport.Steps(Node(NodeRole.Planner, "fast"), Node(NodeRole.ToolsNode, "slow"), Node(NodeRole.Executor, "fast"), null, null, 2);

        var report = Report(steps, ("fast", [1_000, 1_000, 1_000]), ("slow", [8_000, 8_000, 8_000]));

        // 2 x 1 s + 3 x 8 s + 1 x 1 s.
        Assert.Equal(27_000, report.EstimatedMs);
        Assert.Equal("ToolsNode", report.BottleneckNode);
        var slow = Assert.Single(report.Stages, s => s.IsBottleneck);
        Assert.Equal(24_000, slow.EstimatedMs);
        Assert.Equal(89, slow.SharePercent);
        Assert.Contains(report.Tips, t => t.Contains("slow spot") && t.Contains("fast is much faster"));
        Assert.Contains(report.Tips, t => t.Contains("Planner reads directly"));
    }

    [Fact]
    public void A_slow_planner_is_not_told_to_use_a_faster_model_as_if_it_cost_nothing()
    {
        using var _ = Lang.Use("en");
        var steps = NodeBenchmarkReport.Steps(Node(NodeRole.Planner, "strong"), null, Node(NodeRole.Executor, "fast"), null, null, 2);

        var report = Report(steps, ("strong", [6_000, 6_000, 6_000]), ("fast", [1_000, 1_000, 1_000]));

        Assert.Contains(report.Tips, t => t.Contains("normal for the strongest model") && t.Contains("risk"));
        Assert.DoesNotContain(report.Tips, t => t.Contains("much faster"));
    }

    [Fact]
    public void A_swinging_model_is_marked_unstable_and_a_steady_one_is_not()
    {
        using var _ = Lang.Use("en");
        var steps = NodeBenchmarkReport.Steps(Node(NodeRole.Planner, "steady"), null, Node(NodeRole.Executor, "swing"), null, null, 2);

        var report = Report(steps, ("steady", [2_000, 2_200, 2_100]), ("swing", [6_000, 10_000, 21_000]));

        Assert.False(report.Stages[0].Unstable);
        Assert.True(report.Stages[1].Unstable);
        Assert.Contains(report.Tips, t => t.Contains("swing") && t.Contains("swings"));
    }

    [Fact]
    public void Fast_steady_nodes_get_a_plain_all_clear()
    {
        using var _ = Lang.Use("en");
        var steps = NodeBenchmarkReport.Steps(Node(NodeRole.Planner, "a"), null, Node(NodeRole.Executor, "b"), null, null, 2);

        var report = Report(steps, ("a", [1_000, 1_000, 1_000]), ("b", [900, 900, 900]));

        Assert.Contains("No slow spot", Assert.Single(report.Tips));
    }

    [Fact]
    public void No_active_node_says_what_to_add()
    {
        using var _ = Lang.Use("en");

        var report = NodeBenchmarkReport.Build([], [], 3);

        Assert.Empty(report.Stages);
        Assert.Null(report.BottleneckNode);
        Assert.Contains("no active node", Assert.Single(report.Tips));
    }

    [Fact]
    public async Task A_model_shared_by_several_nodes_is_measured_once()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await harness.AddNodeAsync(NodeRole.Planner, "strong");
        await harness.AddNodeAsync(NodeRole.Executor, "cheap");
        await harness.AddNodeAsync(NodeRole.Reviewer, "cheap");
        await harness.AddNodeAsync(NodeRole.Wrapper, "cheap");
        foreach (var _ in Enumerable.Range(0, 6)) harness.Router.On(ScriptedAgent.Other, ScriptedRouter.Text("It totals order lines."));

        var report = await harness.Benchmark.RunAsync();

        Assert.Equal([NodeRole.Planner, NodeRole.Executor, NodeRole.Reviewer, NodeRole.Wrapper], report.Stages.Select(s => s.Role));
        Assert.Equal(3, harness.Router.CallsTo(ScriptedAgent.Other).Count(c => c.Model == "strong"));
        Assert.Equal(3, harness.Router.CallsTo(ScriptedAgent.Other).Count(c => c.Model == "cheap"));
    }

    [Fact]
    public async Task Each_node_is_measured_with_a_context_as_large_as_it_really_reads()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await harness.AddNodeAsync(NodeRole.Planner, "shared");
        await harness.AddNodeAsync(NodeRole.Executor, "shared");
        foreach (var _ in Enumerable.Range(0, 6)) harness.Router.On(ScriptedAgent.Other, ScriptedRouter.Text("It totals order lines."));

        var report = await harness.Benchmark.RunAsync();

        Assert.Equal([NodeBenchmarkReport.LargeContextTokens, NodeBenchmarkReport.SmallContextTokens], report.Stages.Select(s => s.ContextTokens));
        var sizes = harness.Router.CallsTo(ScriptedAgent.Other).Select(c => c.Messages.ToJsonString()).ToList();
        Assert.Equal(6, sizes.Count);
        Assert.Equal(3, sizes.Count(s => s.Length >= NodeBenchmarkReport.LargeContextTokens * 4));
        Assert.Equal(3, sizes.Count(s => s.Length is >= NodeBenchmarkReport.SmallContextTokens * 4 and < NodeBenchmarkReport.LargeContextTokens));
        // Every sample differs, so the provider's prompt cache cannot answer for it.
        Assert.Equal(6, sizes.Distinct().Count());
    }

    [Fact]
    public void Only_a_model_measured_with_the_same_context_is_named_as_faster()
    {
        using var _ = Lang.Use("en");
        var steps = NodeBenchmarkReport.Steps(Node(NodeRole.Planner, "strong"), Node(NodeRole.ToolsNode, "slow"), Node(NodeRole.Executor, "tiny"), null, null, 2);

        var report = Report(steps, ("strong", [8_000, 8_000, 8_000]), ("slow", [8_000, 8_000, 8_000]), ("tiny", [1_000, 1_000, 1_000]));

        Assert.Contains(report.Tips, t => t.Contains("slow spot"));
        Assert.DoesNotContain(report.Tips, t => t.Contains("tiny is much faster"));
    }

    [Fact]
    public async Task A_planner_that_reads_directly_does_not_count_its_tools_node()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var planner = await harness.AddNodeAsync(NodeRole.Planner, "strong", directRead: true);
        await harness.AddNodeAsync(NodeRole.Executor, "cheap");
        var scout = await harness.AddNodeAsync(NodeRole.ToolsNode, "scout");
        await ToolsNodeTests.DelegateAsync(harness, planner.Id, scout.Id, PlannerTools.ReadFile);
        foreach (var _ in Enumerable.Range(0, 6)) harness.Router.On(ScriptedAgent.Other, ScriptedRouter.Text("It totals order lines."));

        var report = await harness.Benchmark.RunAsync();

        Assert.DoesNotContain(report.Stages, s => s.Role == NodeRole.ToolsNode);
        Assert.DoesNotContain(harness.Router.Calls, c => c.Model == "scout");
    }

    [Fact]
    public async Task A_failing_model_is_reported_without_failing_the_benchmark()
    {
        using var _ = Lang.Use("en");
        await using var harness = await OrchestrationHarness.CreateAsync();
        await harness.AddNodeAsync(NodeRole.Planner, "down");
        foreach (var __ in Enumerable.Range(0, 3)) harness.Router.On(ScriptedAgent.Other, _ => throw new NineRouterException("Too many requests", 429));

        var report = await harness.Benchmark.RunAsync();

        var stage = Assert.Single(report.Stages);
        Assert.Equal(3, stage.Failed);
        Assert.Null(stage.MedianMs);
        Assert.Null(report.BottleneckNode);
        Assert.Contains(report.Tips, t => t.Contains("failed to answer 3 time(s)") && t.Contains("Too many requests"));
    }

    [Fact]
    public async Task Planner_history_uses_recorded_thread_times_without_calling_the_router()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await harness.AddStandardNodesAsync();
        harness.Router.On(ScriptedAgent.Planner, harness.Router.SubmitPlan(new ThreadPlan { Summary = "Answer", Answer = "Done" }));
        var (run, _) = await harness.RunAsync("Answer without changing files.");
        var saved = await harness.LoadThreadAsync(run.ThreadId);
        var calls = harness.Router.Calls.Count;

        var sample = Assert.Single(await harness.Benchmark.GetPlannerThreadsAsync());

        Assert.Equal(ThreadStatus.Completed, sample.Status);
        Assert.Equal(saved.Id, sample.ThreadId);
        Assert.Equal(saved.PlannerModel, sample.Model);
        Assert.Equal(1, sample.Turns);
        Assert.Equal(saved.PlannerTokens, sample.Tokens);
        Assert.Equal(saved.PlanningMs, sample.PlanningMs);
        Assert.Equal(saved.PlanningModelMs, sample.ModelMs);
        Assert.Equal(saved.PlanningToolMs, sample.ToolMs);
        Assert.Equal(saved.PlanningQueueMs, sample.QueueMs);
        Assert.Equal(saved.TotalMs, sample.TotalMs);
        Assert.Equal(calls, harness.Router.Calls.Count);
        Assert.Null(sample.Measurement!.FirstPass);
        Assert.Equal(20L, Assert.Single(sample.Measurement.Usage).Tokens);
        var workflow = Assert.IsType<WorkflowMetricsDto>(sample.Measurement.Workflow);
        Assert.Null(workflow.FirstExecutionMs);
        Assert.Equal(0L, workflow.ReusedToolReads);
    }

    [Fact]
    public async Task Planner_usage_follows_each_answer_and_separates_fallback_from_edit_correction()
    {
        await using var harness = await ThreadOrchestratorTests.CreateAsync(addNodes: false);
        var backup = await harness.AddNodeAsync(NodeRole.Planner, "B", isActive: false);
        await harness.AddNodeAsync(NodeRole.Planner, "A", fallbackNodeId: backup.Id);
        await harness.AddNodeAsync(NodeRole.Executor, "B");
        var router = harness.Router;
        const string path = ThreadOrchestratorTests.GreeterFile;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.ReadFile, new { path }, tokens: 11) with { CachedTokens = 4 })
            .On(ScriptedAgent.Planner, _ => throw new NineRouterException("Rate limit", 429))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Change the greeting", Tasks = [ThreadOrchestratorTests.Step("T1", path, "Return Halo")]
            }))
            .OnExecutor(path, ScriptedRouter.Text("Invalid edit"))
            .OnExecutor(path, ScriptedRouter.Edit(ThreadOrchestratorTests.HelloLine, ThreadOrchestratorTests.HalloLine, "Done"));

        var (run, _) = await harness.RunAsync("Change the greeting");
        Assert.Equal(ThreadStatus.Completed, run.Status);
        var thread = Assert.Single(await harness.Benchmark.GetPlannerThreadsAsync());
        var sample = thread.Measurement!;
        var main = Assert.Single(sample.Usage, u => u.Model == "A");
        var second = Assert.Single(sample.Usage, u => u.Model == "B" && u.Role == NodeRole.Planner);
        var edits = Assert.Single(sample.Usage, u => u.Role == NodeRole.Executor);
        Assert.Equal((1, 22L, 4L, 1, 0), (main.Replies, main.Tokens, main.CachedTokens, main.Fallbacks, main.Corrections));
        Assert.Equal((1, 20L, 0), (second.Replies, second.Tokens, second.Fallbacks));
        Assert.Equal((2, 1, 0), (edits.Replies, edits.Corrections, edits.Fallbacks));
        Assert.Equal(thread.Tokens, main.Tokens + second.Tokens);
        Assert.Null(sample.FirstPass);
        Assert.Null(sample.CaseKey);
    }

    [Fact]
    public async Task Planner_history_limits_results_after_excluding_unfinished_and_unmeasured_threads()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        ThreadRun Thread(int minute, ThreadStatus status = ThreadStatus.Completed, long? modelMs = 900) => new()
        {
            Status = status, CompletedAt = start.AddMinutes(minute), PlannerModel = "planner-model", PlanJson = "{}",
            PlanningMs = 1_250, PlanningModelMs = modelMs, PlanningToolMs = 300, PlanningQueueMs = 25
        };
        var measured = Enumerable.Range(0, 12).Select(i => Thread(i, i % 2 == 0 ? ThreadStatus.Failed : ThreadStatus.Completed)).ToArray();
        await using (var db = await harness.CreateDbAsync())
        {
            db.Threads.AddRange(measured);
            db.Threads.AddRange(Thread(12, ThreadStatus.AwaitingInput), Thread(13, modelMs: null));
            await db.SaveChangesAsync();
        }

        var samples = await harness.Benchmark.GetPlannerThreadsAsync();

        Assert.Equal(measured.Reverse().Take(10).Select(t => t.Id), samples.Select(s => s.ThreadId));
        Assert.Contains(samples, s => s.Status == ThreadStatus.Failed);
        Assert.All(samples, sample => Assert.Null(sample.Measurement));
    }
}
