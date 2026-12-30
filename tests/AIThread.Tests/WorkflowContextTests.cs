using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Service.Models;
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
    public async Task Follow_up_only_sees_verified_same_session_file_ranges()
    {
        using var folder = new TempWorkspace();
        const string path = "src/Order.cs";
        const string stable = "src/Stable.cs";
        const string deleted = "src/Deleted.cs";
        const string after = "src/NewMatch.cs";
        var file = folder.Write(path, "ignored header\noriginal order\nignored tail");
        var gone = folder.Write(deleted, "deleted evidence");
        folder.Write(stable, "stable evidence");
        var scope = new WorkspaceScope(folder.Root);
        var project = new ProjectContext(Guid.NewGuid(), "Test", folder.Root, [], [], "test-project");
        var guard = TestSecrets.Guard();
        var tools = new WorkspaceTools(scope, guard);
        var request = new ThreadRequest(ThreadSource.ClaudeCode, "Investigate orders", null, null, null, project.ProjectId, "session");
        WorkflowContext Bind(ThreadRequest turn, ProjectContext context) 
        {
            var workflow = new WorkflowContext(context.ProjectId, turn.Source, turn.SessionId);
            workflow.Bind(context, scope, turn, guard);
            return workflow;
        }
        var first = Bind(request, project);
        async Task Read(string candidate, int line) => await first.ReadAsync(PlannerTools.ReadFile,
            new JsonObject { ["path"] = candidate, ["startLine"] = line, ["endLine"] = line }, scope,
            async () => new PlannerToolOutcome(await tools.ReadFileAsync(candidate, line, line), null), default);
        await Read(path, 2);
        await Read(stable, 1);
        await Read(deleted, 1);
        await first.ReadAsync(PlannerTools.SearchText, new JsonObject { ["query"] = "order" }, scope,
            () => Task.FromResult(new PlannerToolOutcome("stale search result", null)), default);
        folder.Write(after, "order can now be found in an unseen file");
        string Brief(WorkflowContext workflow) => workflow.SessionEvidenceBrief(scope, [path, stable, deleted, after], new HashSet<string>(), 3_000);
        var same = Bind(request with { Prompt = "Follow up" }, project);
        var current = Brief(same);
        Assert.Contains("2| original order", current);
        Assert.DoesNotContain("ignored header", current);
        Assert.DoesNotContain("stale search result", current);
        Assert.DoesNotContain(after, current);
        Assert.Empty(Brief(Bind(request with { SessionId = "different session" }, project)));
        Assert.Empty(Brief(Bind(request with { SessionId = null }, project)));
        Assert.Empty(Brief(Bind(request with { WorkingDirectory = Path.Combine(folder.Root, "src") }, project)));
        Assert.Empty(Brief(Bind(request with { Source = ThreadSource.Telegram }, project)));
        var otherProject = project with { ProjectId = Guid.NewGuid() };
        Assert.Empty(Brief(Bind(request with { ProjectId = otherProject.ProjectId }, otherProject)));

        var timestamp = File.GetLastWriteTimeUtc(file);
        File.WriteAllText(file, "ignored header\nmodified order\nignored tail");
        File.SetLastWriteTimeUtc(file, timestamp);
        File.Delete(gone);
        var remaining = Brief(same);
        Assert.Contains("stable evidence", remaining);
        Assert.DoesNotContain("original order", remaining);
        Assert.DoesNotContain("deleted evidence", remaining);
        Assert.Contains("locate: missing or moved", remaining);
        Assert.Contains(deleted, remaining);
    }

    [Fact]
    public async Task Planner_continues_a_nameless_follow_up_from_masked_reads_not_previous_conclusions()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddStandardNodesAsync();
        const string entry = "src/MessagingExtensions.cs", consumer = "src/OrderConsumer.cs";
        h.Project.Write(entry, "Register<OrderConsumer>();\nnot requested");
        h.Project.Write(consumer, "class OrderConsumer { string Password = \"never-share-AB12!\"; }");
        var router = h.Router;
        // The credential read introduces a new masking vocabulary; the later entry is checked under it too.
        foreach (var path in new[] { consumer, entry })
            router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.ReadFile, new { path, startLine = 1, endLine = 1 }));
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Reviewed.", Answer = "Assume automatic retries." }))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Follow-up.", Answer = "Checked." }));
        await h.RunAsync("Investigate message dispatch", sessionId: "working");
        await h.RunAsync("Which retry policy applies?", sessionId: "working");
        var brief = router.CallsTo(ScriptedAgent.Planner)[3].LastUser;
        Assert.Contains("Entry point | " + entry, brief);
        Assert.Contains("possible dependencies: " + consumer, brief);
        Assert.Contains("1| Register<OrderConsumer>();", brief);
        Assert.Contains(AIThread.Service.Security.SecretRules.PlaceholderPrefix, brief);
        Assert.DoesNotContain("never-share-AB12!", brief);
        Assert.DoesNotContain("not requested", brief);
        Assert.DoesNotContain("Assume automatic retries.", brief);
    }

    [Fact]
    public async Task Changed_dependency_prioritizes_its_transitive_callers_but_not_an_independent_read()
    {
        using var folder = new TempWorkspace();
        var session = new Investigation(folder);
        const string consumer = "src/OrderConsumer.cs", invoice = "src/InvoiceService.cs", price = "src/PriceRules.cs";
        const string independent = "src/HealthController.cs";
        folder.Write(consumer, "class OrderConsumer(InvoiceService service);");
        folder.Write(invoice, "class InvoiceService(PriceRules rules);");
        var file = folder.Write(price, "class PriceRules { int rate = 2; }");
        folder.Write(independent, "class HealthController { }");
        await session.ReadAsync(consumer, invoice, price, independent);
        var modified = File.GetLastWriteTimeUtc(file);
        folder.Write(price, "class PriceRules { int rate = 5; }");
        File.SetLastWriteTimeUtc(file, modified);
        var follow = session.Next();
        var brief = session.Brief(follow);
        Assert.StartsWith("- re-read: changed | ", brief);
        Assert.Contains(price, brief);
        Assert.Contains("re-check: affected caller | Logic | " + invoice, brief);
        Assert.Contains("re-check: affected caller | Consumer | " + consumer, brief);
        Assert.DoesNotContain("class OrderConsumer", brief);
        Assert.DoesNotContain("rate = 2", brief);
        Assert.Contains("1| class HealthController", brief);
        Assert.Null(follow.ReuseFile(session.Scope, invoice, 1, 1));
        Assert.NotNull(follow.ReuseFile(session.Scope, independent, 1, 1));
        Assert.DoesNotContain(independent, session.Brief(follow, [price]));
        Assert.Empty(session.Brief(follow, ["new/Other.cs"]));
        await session.ReadAsync(price);
        var refreshed = session.Brief(session.Next());
        Assert.Contains("rate = 5", refreshed);
        Assert.DoesNotContain("class OrderConsumer", refreshed);
    }

    [Theory]
    [InlineData("package-lock.json")]
    [InlineData("appsettings.json")]
    [InlineData("App.csproj")]
    public async Task A_changed_sibling_input_revokes_only_the_affected_subtree(string name)
    {
        using var folder = new TempWorkspace();
        var session = new Investigation(folder);
        const string source = "orders/src/Worker.cs", other = "accounts/src/Worker.cs";
        folder.Write(source, "original worker");
        folder.Write(other, "independent worker");
        var input = folder.Write("orders/" + name, "version1");
        await session.ReadAsync(source, other);
        var modified = File.GetLastWriteTimeUtc(input);
        File.WriteAllText(input, "version2");
        File.SetLastWriteTimeUtc(input, modified);
        var follow = session.Next();
        Assert.Null(follow.ReuseFile(session.Scope, source, 1, 1));
        var brief = session.Brief(follow);
        Assert.Contains("configuration or manifest changed", brief);
        Assert.DoesNotContain("original worker", brief);
        Assert.Contains("independent worker", brief);
        Assert.DoesNotContain("version1", brief);
        Assert.DoesNotContain("version2", brief);
    }

    [Fact]
    public async Task A_branch_switch_or_masking_change_never_surfaces_old_paths_or_text()
    {
        using var folder = new TempWorkspace();
        folder.Write(".git/HEAD", "ref: refs/heads/a");
        var session = new Investigation(folder);
        const string path = "src/Pending.cs";
        folder.Write(path, "sensitive field");
        await session.ReadAsync(path);
        var follow = session.Next();
        Assert.Contains(path, session.Brief(follow));
        folder.Write(".git/HEAD", "ref: refs/heads/b");
        Assert.Empty(session.Brief(follow));
        Assert.Null(follow.ReuseFile(session.Scope, path, 1, 1));
        Assert.Empty(session.Brief(session.Next()));
        await session.ReadAsync(path);
        folder.Write(ProjectKeyResolver.OverrideFile, """{"secrets":{"deny":["src/Pending.cs"]}}""");
        Assert.Empty(session.Brief(session.Next()));
    }

    [Fact]
    public async Task Outlines_are_path_hints_not_cached_answers_and_do_not_authorize_an_unread_file()
    {
        using var folder = new TempWorkspace();
        var session = new Investigation(folder);
        const string source = "src/MessagePublisher.cs";
        folder.Write(source, "not actually read");
        folder.Write("private.pem", "credential material");
        var workflow = session.Next();
        foreach (var path in new[] { source, "private.pem" })
            await workflow.ReadAsync(PlannerTools.CodeOutline, new JsonObject { ["path"] = path }, session.Scope,
                () => Task.FromResult(new PlannerToolOutcome("previous outline contents", null)), default);
        var next = session.Next();
        var brief = session.Brief(next);
        Assert.Contains("Publisher | " + source, brief);
        Assert.DoesNotContain("previous outline contents", brief);
        Assert.DoesNotContain("private.pem", brief);
        Assert.DoesNotContain("not actually read", brief);
        Assert.Null(next.ReuseFile(session.Scope, source, 1, 1));
        Assert.Throws<OperationCanceledException>(() => next.SessionEvidenceBrief(session.Scope, [], new HashSet<string>(), 500,
            new CancellationToken(canceled: true)));
    }

    private sealed class Investigation(TempWorkspace folder)
    {
        private readonly ProjectContext _project = new(Guid.NewGuid(), "Test", folder.Root, [], [], "test-project");
        private readonly AIThread.Service.Security.SecretGuard _guard = TestSecrets.Guard();
        internal WorkspaceScope Scope { get; } = new(folder.Root);

        internal WorkflowContext Next()
        {
            var request = new ThreadRequest(ThreadSource.Dashboard, "Follow up", null, null, folder.Root, _project.ProjectId, "session");
            var workflow = new WorkflowContext(_project.ProjectId, request.Source, request.SessionId);
            workflow.Bind(_project, Scope, request, _guard);
            return workflow;
        }

        internal async Task ReadAsync(params string[] paths)
        {
            var workflow = Next();
            var tools = new WorkspaceTools(Scope, _guard);
            foreach (var path in paths)
                await workflow.ReadAsync(PlannerTools.ReadFile, new JsonObject { ["path"] = path }, Scope,
                    async () => new(await tools.ReadFileAsync(path, null, null), null), default);
        }

        internal string Brief(WorkflowContext workflow, string[]? candidates = null) =>
            workflow.SessionEvidenceBrief(Scope, candidates ?? [], new HashSet<string>(), 3_000);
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
