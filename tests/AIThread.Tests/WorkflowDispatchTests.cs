using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;

namespace AIThread.Tests;

public class WorkflowDispatchTests
{
    private static WorkflowStepDto Sample(string key, int start, int end, params string[] dependencies) =>
        new(key, dependencies, 0, start, end, "model", "single", "Succeeded", 12, 0, 0, end - start, 0);

    [Fact]
    public void Replay_obeys_both_fan_in_and_group_slots_and_rejects_incomplete_graphs()
    {
        WorkflowStepDto[] steps = [Sample("A", 0, 20), Sample("B", 0, 40), Sample("C", 40, 45, "A", "B")];
        WorkflowReplayDto Run(int slots) => WorkflowReplay.Simulate(Guid.NewGuid(), steps, slots, 2, false, 80);
        Assert.Equal(65, Run(1).SimulatedMs);
        Assert.Equal(45, Run(2).SimulatedMs);
        steps[0] = steps[0] with { Group = "A" };
        steps[1] = steps[1] with { Group = "A" };
        Assert.Equal(45, Run(1).SimulatedMs);
        Assert.Throws<AppValidationException>(() => Run(0));
        Assert.Throws<AppValidationException>(() => Run(65));
        steps[2] = steps[2] with { Requires = ["never"] };
        Assert.Throws<AppValidationException>(() => Run(1));
        steps[2] = steps[2] with { Requires = ["C"] };
        Assert.Throws<AppValidationException>(() => Run(1));
    }

    [Fact]
    public void Adaptive_window_backs_off_and_recovers_without_exceeding_the_configured_ceiling()
    {
        var window = new DispatchWindow(6, true);
        window.Observe(true, true);
        Assert.Equal(3, window.Limit);
        window.Observe(true, false);
        window.Observe(true, false);
        Assert.Equal(1, window.Limit);
        for (var i = 0; i < 50; i++) window.Observe(false, true);
        Assert.Equal(6, window.Limit);
        var capacity = new DispatchWindow(6, false);
        capacity.Observe(true, false);
        Assert.Equal(6, capacity.Limit);
    }

    [Fact]
    public async Task Optimization_is_opt_in_bounded_and_restores_previous_limit_on_regression()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var optimizer = h.Service<IWorkflowOptimizer>();
        void Runs(bool pressure, bool passed)
        {
            for (var i = 0; i < 6; ++i)
                optimizer.Observe(new ThreadBenchmarkDto("other", "a", null, passed, 0, 1, 1, 50, null, null, 0, 0, [],
                    Workflow: new(SlotLimit: optimizer.Limit(5), Steps: [Sample("A", 0, 40) with { Pressure = pressure }])), 5);
        }
        Runs(true, true);
        Assert.Equal(5, optimizer.Limit(5));
        Assert.Null(optimizer.Report(5).SuggestedLimit);
        var recommendation = optimizer.Configure(new("recommend", 5), 5);
        Assert.Equal(4, recommendation.SuggestedLimit);
        Assert.Equal(5, optimizer.Limit(5));
        Assert.Throws<AppValidationException>(() => optimizer.Configure(new("auto", 5), 5));
        Assert.Throws<AppValidationException>(() => optimizer.Configure(new("auto", 6, true), 5));
        optimizer.Configure(new("auto", 4, true), 5);
        Runs(true, true);
        Assert.Equal(3, optimizer.Limit(5));
        Assert.Equal(2, optimizer.Limit(2));
        Runs(false, false);
        Assert.Equal("regression", optimizer.Report(5).History[0].Reason);
        Assert.Equal(4, optimizer.Limit(5));
        Assert.Equal(3, optimizer.Undo(5).EffectiveLimit);
        Assert.Throws<AppValidationException>(() => optimizer.Undo(5));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Independent_files_share_a_call_and_fall_back_per_invalid_member(bool malformedSecond)
    {
        await using var h = await OrchestrationHarness.CreateAsync(s => s.MaxParallelTasks = 1);
        await h.AddStandardNodesAsync();
        var plan = new ThreadPlan { Summary = "Add adjacent examples", Tasks = [
            new() { Id = "T1", File = "A.cs", Title = "Add A", Instruction = "Declare class A", Action = "create", Batch = "pair" },
            new() { Id = "T2", File = "B.cs", Title = "Add B", Instruction = "Declare class B", Action = "create", Batch = "pair" }] };
        var a = ScriptedRouter.Create("public class A {}", "Added A");
        var b = ScriptedRouter.Create("public class B {}", "Added B");
        var reply = JsonSerializer.Serialize(new { T1 = a.Content, T2 = malformedSecond ? "not an edit" : b.Content });
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(plan))
            .OnExecutor("A.cs", ScriptedRouter.Text(reply, 21)).OnExecutor("B.cs", b)
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Done"));
        var (result, observer) = await h.RunAsync("Add classes A and B");
        Assert.True(result.Status == ThreadStatus.Completed, observer.Final);
        Assert.Equal(malformedSecond ? 2 : 1, h.Router.CallsTo(ScriptedAgent.Executor).Count);
        Assert.Contains("class A", h.ReadFile("A.cs"));
        Assert.Contains("class B", h.ReadFile("B.cs"));
        var replay = await h.Benchmark.ReplayAsync(result.ThreadId, 4);
        Assert.Equal(2, replay.Steps.Count);
        Assert.Equal(42 + (malformedSecond ? b.TotalTokens : 0), replay.Steps.Sum(s => s.Tokens));
        Assert.All(replay.Steps, s => Assert.Equal("T1", s.Group));
        Assert.Equal("composite", replay.Steps[0].Decision);
        await h.Rollback.RollbackAsync(result.ThreadId);
        Assert.False(File.Exists(Path.Combine(h.Project.Root, "A.cs")));
        Assert.False(File.Exists(Path.Combine(h.Project.Root, "B.cs")));
    }

    [Fact]
    public async Task Local_transformation_has_no_executor_charge_and_still_rolls_back()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddStandardNodesAsync();
        const string before = "public class OrderDto\n{\n}\n";
        h.Project.Write("Orders.cs", before);
        var task = new PlanTask { Id = "T1", File = "Orders.cs", Title = "Order count", Instruction = "Add integer Count",
            Transform = new() { Kind = "addProperty", Target = "OrderDto", Expected = "public class OrderDto", Name = "Count", Type = "int" } };
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan { Summary = "Order count", Tasks = [task] }))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Done"));
        var (result, observer) = await h.RunAsync("Add order count");
        Assert.True(result.Status == ThreadStatus.Completed, observer.Final);
        Assert.Empty(h.Router.CallsTo(ScriptedAgent.Executor));
        Assert.Contains("int Count", h.ReadFile("Orders.cs"));
        var step = Assert.Single((await h.Benchmark.ReplayAsync(result.ThreadId, 1)).Steps);
        Assert.Null(step.Model);
        Assert.Equal(0, step.Tokens);
        await h.Rollback.RollbackAsync(result.ThreadId);
        Assert.Equal(before, h.ReadFile("Orders.cs"));
    }
}
