using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using AIThread.Service.Orchestration;
using AIThread.Service.Workspace;
using Microsoft.EntityFrameworkCore;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public class TaskPriorityTests
{
    [Theory]
    [InlineData(ExecutorRoutingMode.Adaptive, false, true, true)]
    [InlineData(ExecutorRoutingMode.Adaptive, false, false, false)]
    [InlineData(ExecutorRoutingMode.Recommendation, false, true, false)]
    [InlineData(ExecutorRoutingMode.Capacity, true, true, true)]
    public async Task A_long_verified_tail_changes_dispatch_only_with_matching_evidence_and_opt_in(
        string mode, bool automatic, bool enough, bool weighted)
    {
        await using var h = await OrchestrationHarness.CreateAsync(s => s.MaxParallelTasks = 1);
        await h.AddStandardNodesAsync();
        var node = Assert.Single(await h.Nodes.GetActiveAsync(NodeRole.Executor));
        var routing = h.Service<IExecutorRouting>();
        await routing.SetModeAsync(mode);
        if (automatic) h.Service<IWorkflowOptimizer>().Configure(new("auto", 1, true), 1);
        var report = await routing.GetAsync(h.ProjectId);
        await using (var db = await h.CreateDbAsync())
        {
            for (var i = 0; i < report.MinimumSamples; i++)
            {
                db.Threads.Add(Sample(report, node, "Root.cs", 250, false));
                db.Threads.Add(Sample(report, node, "Leaf.cs", 250, true));
                // A slow independent Python file is not evidence for a dependent task. Neither is a rollback.
                db.Threads.Add(Sample(report, node, "root.py", 15000, false));
                var tail = Sample(report, node, "leaf.py", 3000, true);
                if (!enough && i == 0) tail.RolledBackAt = DateTime.UtcNow;
                db.Threads.Add(tail);
            }
            await db.SaveChangesAsync();
        }

        var order = await RunSerialAsync(h, [Create("A"), Create("B"), Create("C", "A"),
            Step("D", "output.py", "Add the output", PlanTask.Create, "B")]);
        string[] expected = weighted ? ["B", "D", "A", "C"] : ["A", "B", "C", "D"];
        Assert.Equal(expected, order);
    }

    [Fact]
    public async Task Cold_start_ranks_distinct_descendants_once_then_keeps_plan_order()
    {
        await using var h = await OrchestrationHarness.CreateAsync(s => s.MaxParallelTasks = 1);
        await h.AddStandardNodesAsync();
        // Equal depth. A's diamond has three descendants, not four. B unlocks four through one child.
        var order = await RunSerialAsync(h, [Create("A"), Create("B"), Create("C", "A"), Create("D", "A"),
            Create("E", "C", "D"), Create("F", "B"), Create("G", "F"), Create("H", "F"), Create("I", "F")]);
        Assert.Equal(["B", "A", "F", "C", "D", "E", "G", "H", "I"], order);
    }

    [Fact]
    public async Task A_local_edit_fills_a_spare_slot_while_models_are_busy_and_a_later_batch_reorders_only_pending_work()
    {
        await using var h = await OrchestrationHarness.CreateAsync(s => s.MaxParallelTasks = 2);
        var node = await h.AddNodeAsync(NodeRole.Executor, "model");
        await h.Service<IExecutorRouting>().SetModeAsync(ExecutorRoutingMode.Adaptive);
        var thread = new ThreadRun { ProjectId = h.ProjectId };
        await using (var db = await h.CreateDbAsync())
        {
            db.Threads.Add(thread);
            await db.SaveChangesAsync();
        }
        var bus = h.Service<IEventBus>();
        var recorder = new ThreadRecorder(h.Service<IDbContextFactory<AIThreadDbContext>>(), bus, h.Service<IActivityLogService>(), thread);
        var first = new ThreadPlan { Summary = "Add classes", Tasks = [Create("A", "seed"), Create("B"), Create("C"),
            new() { Id = "local", File = "Orders.cs", Title = "Count", Instruction = "Add Count",
                Transform = new() { Kind = "addProperty", Target = "OrderDto", Expected = "public class OrderDto", Name = "Count", Type = "int" } }] };
        var later = new ThreadPlan { Summary = "Extend C", Tasks = [Step("D", "C.cs", "Add Name")] };
        later.Tasks[0].After = ["C"];
        var feed = new ExecutionFeed([new TaskResult("seed", "Seed.cs", ThreadTaskStatus.Succeeded, "Ready", null, null, 1, 1)]);
        feed.Add(new(first, first.Tasks, await recorder.CreateTasksAsync(first)));
        var final = new FeedBatch(later, later.Tasks, await recorder.CreateTasksAsync(later, 5));
        h.Project.Write("Orders.cs", "public class OrderDto\n{\n}\n");
        foreach (var name in new[] { "A", "B", "C" })
            h.Router.OnExecutor($"{name}.cs", ScriptedRouter.Create($"public class {name} {{}}", "Added"));
        h.Router.OnExecutor("C.cs", ScriptedRouter.Edit("public class C {}", "public class C { public string Name = \"C\"; }", "Named"));

        using var local = bus.Subscribe(e => e.Type == AppEventTypes.TaskUpdated &&
            e.Data is ThreadTaskDto { TaskKey: "local", Status: ThreadTaskStatus.Succeeded });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var settings = await h.Service<ISettingService>().GetRuntimeAsync(timeout.Token);
        var request = new ExecutionRequest(first, [], [node], new WorkspaceScope(h.Project.Root), settings, Feed: feed);
        var slots = new List<NodeSlot>();
        try
        {
            for (var i = 0; i < node.MaxConcurrency; i++)
                slots.Add(await h.Service<INodeConcurrencyLimiter>().AcquireAsync(node, timeout.Token));
            var run = h.Service<IExecutionEngine>().RunAsync(request, recorder, new ClientProgress(new RecordingObserver(), false), timeout.Token);
            await local.Reader.ReadAsync(timeout.Token);
            Assert.Contains("int Count", h.ReadFile("Orders.cs"));
            Assert.Empty(h.Router.CallsTo(ScriptedAgent.Executor));
            feed.Add(final);
            feed.Complete();
            await feed.Reader.Completion.WaitAsync(timeout.Token); // The new edge is known before A can finish.
            slots[0].Dispose(); // Leave one model slot for all four requests.
            var summary = await run;
            Assert.Equal(["seed", "A", "B", "C", "local", "D"], summary.Results.Select(r => r.TaskKey));
            Assert.All(summary.Results, r => Assert.Equal(ThreadTaskStatus.Succeeded, r.Status));
            var calls = h.Router.CallsTo(ScriptedAgent.Executor);
            Assert.Equal(4, calls.Count);
            Assert.Contains("Target file: A.cs", calls[0].LastUser);
            Assert.Contains("Target file: C.cs", calls[1].LastUser);
            Assert.Contains("string Name", h.ReadFile("C.cs"));
        }
        finally
        {
            foreach (var slot in slots) slot.Dispose();
        }
    }

    private static PlanTask Create(string id, params string[] dependencies) =>
        Step(id, $"{id}.cs", $"Add class {id}", PlanTask.Create, dependencies);

    private static async Task<List<string>> RunSerialAsync(OrchestrationHarness h, List<PlanTask> tasks)
    {
        var order = new List<string>();
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan { Summary = "Implement the outputs", Tasks = tasks }))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Done"));
        foreach (var task in tasks)
            h.Router.OnExecutor(task.File, _ =>
            {
                order.Add(task.Id);
                return ScriptedRouter.Create(task.File.EndsWith(".py") ? "value = 1" : $"class {task.Id} {{}}", "Added");
            });
        var (result, observer) = await h.RunAsync("Implement the outputs");
        Assert.True(result.Status == ThreadStatus.Completed, observer.Final);
        Assert.Equal(tasks.Select(t => t.Id), (await h.LoadThreadAsync(result.ThreadId)).Tasks.OrderBy(t => t.Order).Select(t => t.TaskKey));
        return order;
    }

    private static ThreadRun Sample(ExecutorRoutingReportDto report, AiNode node, string file, long ms, bool dependent)
    {
        var sample = new ExecutorTaskSampleDto("T1", node.Id, node.Model, "backend", false, true, "review:common", ms, PlanTask.Create);
        return new ThreadRun
        {
            ProjectId = report.ProjectId, PlanJson = "{}", Status = ThreadStatus.Completed, CompletedAt = DateTime.UtcNow,
            BenchmarkJson = JsonSerializer.Serialize(new ThreadBenchmarkDto("singleEdit", "configuration", null, true, 0, 1, 1,
                ms, 5, 10, 0, 0, [], new ExecutorEvidenceDto(report.Snapshot.Scope, [sample]))),
            Tasks = [new ThreadTask
            {
                TaskKey = "T1", NodeId = node.Id, Model = node.Model, Action = PlanTask.Create, FilePath = file,
                Instruction = "Add class", DependsOn = dependent ? "base" : null, Status = ThreadTaskStatus.Succeeded, DurationMs = ms
            }]
        };
    }
}
