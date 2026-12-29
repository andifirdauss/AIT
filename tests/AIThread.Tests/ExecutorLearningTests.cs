using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Orchestration;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public class ExecutorLearningTests
{
    [Fact]
    public async Task Opposite_specialists_do_not_cancel_each_other_or_spill_into_an_unseen_profile()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddNodeAsync(NodeRole.Planner, "planner");
        var a = await h.AddNodeAsync(NodeRole.Executor, "default", priority: 1);
        var b = await h.AddNodeAsync(NodeRole.Executor, "specialist");
        var routing = h.Service<IExecutorRouting>();
        await routing.SetModeAsync(ExecutorRoutingMode.Adaptive);
        var report = await routing.GetAsync(h.ProjectId);
        await using (var db = await h.CreateDbAsync())
        {
            foreach (var node in new[] { a, b })
            for (var i = 0; i < report.MinimumSamples; i++)
            {
                db.Threads.Add(Sample(report, node, node == b));
                db.Threads.Add(Sample(report, node, node == a, file: "src/handler.py"));
                db.Threads.Add(Sample(report, node, node == a, size: 1100));
                db.Threads.Add(Sample(report, node, node == a, action: PlanTask.Create));
            }
            await db.SaveChangesAsync();
        }
        var snapshot = (await routing.GetAsync(h.ProjectId)).Snapshot;
        Assert.Null(Assert.Single(snapshot.Kinds, k => k.Kind == "backend").RecommendedNodeId);
        Assert.Equal(a.Id, ExecutorEvidence.ForTask(snapshot, Step("T1", "src/other.py", "Change"))!.RecommendedNodeId);
        Assert.Equal(a.Id, ExecutorEvidence.ForTask(snapshot, Step("T1", GreeterFile, new string('x', 1100)))!.RecommendedNodeId);
        Assert.Equal(a.Id, ExecutorEvidence.ForTask(snapshot, Step("T1", "src/New.cs", "Add", PlanTask.Create))!.RecommendedNodeId);
        var unseen = ExecutorEvidence.ForTask(snapshot, Step("T1", GreeterFile, "Change", PlanTask.Edit, "T0"))!;
        Assert.Null(unseen.RecommendedNodeId);
        Assert.Equal("profile", unseen.Reason);
        Assert.DoesNotContain("handler.py", JsonSerializer.Serialize(snapshot));

        h.Project.Write(GreeterFile, Greeter);
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan
        {
            Summary = "Greeting", Tasks = [Step("T1", GreeterFile, "Return Halo")]
        })).OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"));
        var (result, _) = await h.RunAsync("Change the greeting");
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal(b.Model, Assert.Single(h.Router.CallsTo(ScriptedAgent.Executor)).Model);
    }

    [Theory]
    [InlineData("rollback")]
    [InlineData("corrections")]
    public async Task A_clean_looking_winner_with_many_reversals_or_corrections_is_not_preferred(string risk)
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var a = await h.AddNodeAsync(NodeRole.Executor, "a");
        var b = await h.AddNodeAsync(NodeRole.Executor, "b");
        var routing = h.Service<IExecutorRouting>();
        var report = await routing.GetAsync(h.ProjectId);
        await using (var db = await h.CreateDbAsync())
        {
            for (var i = 0; i < report.MinimumSamples; i++)
            {
                db.Threads.Add(Sample(report, a, false));
                db.Threads.Add(Sample(report, b, true));
                db.Threads.Add(Sample(report, b, true, rollback: risk == "rollback", corrected: risk == "corrections"));
            }
            await db.SaveChangesAsync();
        }
        var evidence = ExecutorEvidence.ForTask((await routing.GetAsync(h.ProjectId)).Snapshot, Step("T1", GreeterFile, "Change"))!;
        Assert.Null(evidence.RecommendedNodeId);
        Assert.Equal(risk, evidence.Reason);
        var leader = Assert.Single(evidence.Models, m => m.NodeId == b.Id);
        Assert.Equal(report.MinimumSamples, leader.ComparedPassed);
        Assert.Equal(report.MinimumSamples, risk == "rollback" ? leader.RolledBack : leader.Corrected);
    }

    [Fact]
    public async Task Consistent_repairs_break_a_quality_tie_without_counting_as_extra_inspections()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var a = await h.AddNodeAsync(NodeRole.Executor, "a");
        var b = await h.AddNodeAsync(NodeRole.Executor, "b");
        var routing = h.Service<IExecutorRouting>();
        var report = await routing.GetAsync(h.ProjectId);
        await using (var db = await h.CreateDbAsync())
        {
            for (var i = 0; i < report.MinimumSamples; i++)
            {
                db.Threads.Add(Sample(report, a, true));
                db.Threads.Add(Sample(report, b, true));
                db.Threads.Add(Sample(report, a, true, corrected: true));
                db.Threads.Add(Sample(report, a, true, corrected: true));
            }
            await db.SaveChangesAsync();
        }
        var evidence = ExecutorEvidence.ForTask((await routing.GetAsync(h.ProjectId)).Snapshot, Step("T1", GreeterFile, "Change"))!;
        Assert.Equal(b.Id, evidence.RecommendedNodeId);
        Assert.Equal("fewerCorrections", evidence.Reason);
        Assert.Equal(report.MinimumSamples, Assert.Single(evidence.Models, m => m.NodeId == a.Id).Compared);
    }

    [Theory]
    [InlineData(400, 1000, "tokens")]
    [InlineData(0, 1000, "uncertain")]
    [InlineData(400, 1500, "finishEstimate")]
    public async Task Tokens_only_break_clean_ties_with_complete_usage_and_similar_latency(int cost, long duration, string expected)
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var a = await h.AddNodeAsync(NodeRole.Executor, "a");
        var b = await h.AddNodeAsync(NodeRole.Executor, "b");
        var routing = h.Service<IExecutorRouting>();
        var report = await routing.GetAsync(h.ProjectId);
        await using (var db = await h.CreateDbAsync())
        {
            for (var i = 0; i < report.MinimumSamples; i++)
            {
                db.Threads.Add(Sample(report, a, true));
                db.Threads.Add(Sample(report, b, true, tokens: cost, duration: duration));
            }
            await db.SaveChangesAsync();
        }
        var evidence = ExecutorEvidence.ForTask((await routing.GetAsync(h.ProjectId)).Snapshot, Step("T1", GreeterFile, "Change"))!;
        Assert.Equal(expected, evidence.Reason);
        Guid? winner = expected switch { "tokens" => b.Id, "finishEstimate" => a.Id, _ => null };
        Assert.Equal(winner, evidence.RecommendedNodeId);
        var profile = Assert.Single(evidence.Models, m => m.NodeId == b.Id);
        if (cost == 0) Assert.Null(profile.MeanTokens);
        else Assert.Equal((long)cost, profile.MeanTokens);
    }

    [Fact]
    public async Task Old_passes_cannot_outvote_a_recent_reversal_in_performance()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var a = await h.AddNodeAsync(NodeRole.Executor, "a");
        var b = await h.AddNodeAsync(NodeRole.Executor, "b");
        var routing = h.Service<IExecutorRouting>();
        var report = await routing.GetAsync(h.ProjectId);
        await using (var db = await h.CreateDbAsync())
        {
            for (var i = 0; i < 24; i++)
            {
                db.Threads.Add(Sample(report, a, true, age: 28));
                db.Threads.Add(Sample(report, a, false));
                db.Threads.Add(Sample(report, b, false, age: 28));
                db.Threads.Add(Sample(report, b, true));
            }
            await db.SaveChangesAsync();
        }
        var evidence = ExecutorEvidence.ForTask((await routing.GetAsync(h.ProjectId)).Snapshot, Step("T1", GreeterFile, "Change"))!;
        Assert.Equal(b.Id, evidence.RecommendedNodeId);
        var leader = Assert.Single(evidence.Models, m => m.NodeId == b.Id);
        Assert.Equal((24, 48), (leader.ComparedPassed, leader.Compared));
        Assert.InRange(leader.WeightedPassRate!.Value, 0.79, 0.81);
    }

    private static ThreadRun Sample(ExecutorRoutingReportDto report, AiNode node, bool passed, string file = "src/Greeter.cs",
        string action = PlanTask.Edit, int size = 30, bool rollback = false, bool corrected = false,
        int tokens = 1000, long duration = 1000, int age = 0)
    {
        var time = DateTime.UtcNow.AddDays(-age);
        var sample = new ExecutorTaskSampleDto("T1", node.Id, node.Model, "backend", corrected, corrected ? null : passed,
            corrected ? null : "review:common", duration, action);
        return new ThreadRun
        {
            ProjectId = report.ProjectId, PlanJson = "{}", CreatedAt = time, CompletedAt = time,
            Status = rollback ? ThreadStatus.RolledBack : ThreadStatus.Completed, RolledBackAt = rollback ? time : null,
            BenchmarkJson = JsonSerializer.Serialize(new ThreadBenchmarkDto("singleEdit", "configuration", null, passed, 0, 1, 1,
                duration, 5, 10, 0, 0, [], new ExecutorEvidenceDto(report.Snapshot.Scope, [sample]))),
            Tasks = [new ThreadTask
            {
                TaskKey = "T1", NodeId = node.Id, Model = node.Model, Action = action, FilePath = file,
                Instruction = new string('x', size), Status = ThreadTaskStatus.Succeeded, Tokens = tokens, DurationMs = duration
            }]
        };
    }
}
