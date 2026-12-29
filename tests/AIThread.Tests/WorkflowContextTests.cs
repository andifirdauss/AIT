using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Service.Orchestration;
using AIThread.Service.Workspace;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public sealed class WorkflowContextTests
{
    [Fact]
    public async Task Identical_in_flight_queries_share_work_but_a_new_query_runs_again()
    {
        using var project = new TempWorkspace();
        var scope = new WorkspaceScope(project.Root);
        var workflow = new WorkflowContext();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async Task<PlannerToolOutcome> Read()
        {
            Interlocked.Increment(ref calls);
            await waiting.Task;
            return new("one result", null);
        }
        var first = workflow.ReadAsync(PlannerTools.SearchText, new JsonObject { ["query"] = "name", ["path"] = "src" }, scope, Read, default);
        var second = workflow.ReadAsync(PlannerTools.SearchText, new JsonObject { ["path"] = "src", ["query"] = "name" }, scope, Read, default);
        try { Assert.Equal(1, calls); }
        finally { waiting.SetResult(); }
        Assert.All(await Task.WhenAll(first, second), result => Assert.Equal("one result", result.Output));
        await workflow.ReadAsync(PlannerTools.SearchText, new JsonObject { ["query"] = "name", ["path"] = "src" }, scope, Read, default);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Evidence_is_limited_to_an_authorized_current_reference()
    {
        using var project = new TempWorkspace();
        var file = project.Write("src/Rules.cs", "current evidence");
        project.Write("src/Untouched.cs", "independent evidence");
        const string protectedFile = "private.pem";
        project.Write(protectedFile, "credential material");
        var scope = new WorkspaceScope(project.Root);
        var workflow = new WorkflowContext();
        var tools = new WorkspaceTools(scope, TestSecrets.Guard());
        async Task<PlannerToolOutcome> Read(string path) => await workflow.ReadAsync(PlannerTools.ReadFile,
            new JsonObject { ["path"] = path, ["startLine"] = 1, ["endLine"] = 1 }, scope,
            async () => new PlannerToolOutcome(await tools.ReadFileAsync(path, 1, 1), null), default);
        await Read("src/Rules.cs");
        await Read("src/Untouched.cs");
        await Read(protectedFile);
        var review = new PlanTask { Context = [new ContextRef { File = "src/Rules.cs", StartLine = 1, EndLine = 1 }] };
        var brief = workflow.EvidenceBrief(scope, [review], 500);
        Assert.Contains("current evidence", brief);
        Assert.DoesNotContain("independent evidence", brief);
        Assert.Null(workflow.ReuseFile(scope, protectedFile, 1, 1));
        workflow.WorkspaceChanged(file);
        File.WriteAllText(file, "replacement evidence");
        Assert.Empty(workflow.EvidenceBrief(scope, [review], 500));
        Assert.Equal(await tools.ReadFileAsync("src/Untouched.cs", 1, 1), workflow.ReuseFile(scope, "src/Untouched.cs", 1, 1));
        await Read("src/Rules.cs");
        Assert.Contains("replacement evidence", workflow.EvidenceBrief(scope, [review], 500));
        // A different version created outside AIT also invalidates a cached read.
        File.WriteAllText(file, "substantially different evidence");
        Assert.Null(workflow.ReuseFile(scope, "src/Rules.cs", 1, 1));
    }

    [Fact]
    public async Task Single_slot_starts_blocking_steps_first_and_keeps_plan_order_on_a_tie()
    {
        await using var h = await OrchestrationHarness.CreateAsync(s => s.MaxParallelTasks = 1);
        await h.AddStandardNodesAsync();
        const string delayed = "src/Independent.cs", middle = "src/Intermediate.cs", last = "src/Consumer.cs";
        var router = h.Router;
        h.Project.Write(GreeterFile, Greeter);
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
        {
            Summary = "Change greeting and add callers.",
            Tasks = [Step("T1", delayed, "Create stand-alone class", "create"), Step("T2", GreeterFile, "Update greeting"),
                Step("T3", middle, "Make Intermediate", "create", "T2"), Step("T4", last, "Make Consumer", "create", "T3")]
        })).OnExecutor(delayed, ScriptedRouter.Create("public class Independent {}", "Independent added."))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Greeting changed."))
            .OnExecutor(middle, ScriptedRouter.Create("public class Intermediate {}", "Intermediate added."))
            .OnExecutor(last, ScriptedRouter.Create("public class Consumer {}", "Consumer added."))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Examples updated."));
        var (result, observer) = await h.RunAsync("Update examples");
        var thread = await h.LoadThreadAsync(result.ThreadId);
        Assert.True(result.Status == ThreadStatus.Completed, $"{thread.Error}\n{observer.Final}");
        var calls = router.CallsTo(ScriptedAgent.Executor);
        Assert.Collection(calls,
            call => Assert.Contains($"Target file: {GreeterFile}", call.LastUser),
            call => { Assert.Contains($"Target file: {middle}", call.LastUser); Assert.Contains("Greeting changed.", call.LastUser); },
            call => Assert.Contains($"Target file: {delayed}", call.LastUser),
            call => Assert.Contains($"Target file: {last}", call.LastUser));
        Assert.Equal(["T1", "T2", "T3", "T4"], thread.Tasks.OrderBy(task => task.Order).Select(task => task.TaskKey));
        Assert.NotNull(ThreadBenchmark.Read(thread.BenchmarkJson)!.Workflow!.CriticalPathMs);
    }

    [Fact]
    public async Task Correction_uses_current_target_and_only_the_latest_failed_reply()
    {
        await using var h = await OrchestrationHarness.CreateAsync(s => s.ExecutorMaxRetries = 2);
        await h.AddNodeAsync(NodeRole.Planner, "planner-model");
        await h.AddNodeAsync(NodeRole.Executor, "executor-model");
        h.Project.Write(GreeterFile, Greeter);
        const string latest = "    public string Hello() => \"edited elsewhere\";";
        var router = h.Router;
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Update greeting", Tasks = [Step("T1", GreeterFile, "Return Halo")] }))
            .OnExecutor(GreeterFile, _ =>
            {
                h.Project.Write(GreeterFile, Greeter.Replace(HelloLine, latest, StringComparison.Ordinal));
                return ScriptedRouter.Edit(HelloLine, HalloLine, "first rejected reply");
            })
            .OnExecutor(GreeterFile, ScriptedRouter.Text("second rejected reply"))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(latest, HalloLine, "Updated"));

        var (result, _) = await h.RunAsync("Change greeting");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        var finalTry = router.CallsTo(ScriptedAgent.Executor)[2].Messages.ToJsonString();
        Assert.Contains("edited elsewhere", finalTry);
        Assert.Contains("second rejected reply", finalTry);
        Assert.DoesNotContain("first rejected reply", finalTry);
        Assert.Contains(HalloLine, h.ReadFile(GreeterFile));
    }

    [Fact]
    public void Plan_escalation_uses_changed_files_and_never_calls_database_work_fast()
    {
        Assert.Equal(WorkflowPath.Fast, WorkflowPaths.ForPlan(new ThreadPlan { Tasks = [Step("T1", GreeterFile, "Update greeting")] }, WorkflowPath.Standard));
        Assert.Equal(WorkflowPath.Standard, WorkflowPaths.ForPlan(new ThreadPlan { Tasks = [Step("T1", GreeterFile, "Update greeting")],
            Test = new TestPlan { Level = TestPlan.Api } }, WorkflowPath.Fast));
        Assert.Equal(WorkflowPath.Deep, WorkflowPaths.ForPlan(new ThreadPlan { Tasks = [Step("T1", "src/Migrations/Update.cs", "Update the schema")] }, WorkflowPath.Fast));
    }
}
