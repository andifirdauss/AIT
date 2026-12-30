using System.Text.Json.Nodes;
using AIThread.Common.Chat;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Background;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public class RecoveryCheckpointTests
{
    private const string Reference = "src/Words.cs";
    private const string Next = "src/Usage.cs";

    private static async Task<Guid> PartialAsync(OrchestrationHarness h, string session, ThreadSource source = ThreadSource.ClaudeCode)
    {
        h.Project.Write(Reference, "class Words { }");
        h.Project.Write(FarewellFile, "class Farewell { }");
        var edit = Step("T2", FarewellFile, "Add the Bye method.", "edit", "T1");
        edit.Context = [new ContextRef { File = Reference }];
        var plan = new ThreadPlan
        {
            Summary = "Update both greetings and create usage.",
            Contract = [new ContractItem { Name = "Greeting", Value = "Halo" }],
            Tasks = [Step("T1", GreeterFile, "Adjust the greeting."), edit, Step("T3", Next, "Add usage.", "create", "T2")]
        };
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(plan))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "The greeting is ready."))
            .OnExecutor(FarewellFile, _ => throw new NineRouterException("Quota exhausted", 429))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Partial."));
        var (result, _) = await h.RunAsync("Ganti sapaan dan tambahkan contoh", source, session);
        var thread = await h.LoadThreadAsync(result.ThreadId);
        Assert.Equal([ThreadTaskStatus.Succeeded, ThreadTaskStatus.Failed, ThreadTaskStatus.Skipped],
            thread.Tasks.OrderBy(t => t.Order).Select(t => t.Status));
        return result.ThreadId;
    }

    private static void ScriptRemaining(OrchestrationHarness h) => h.Router
        .OnExecutor(FarewellFile, ScriptedRouter.Edit("class Farewell { }", "class Farewell { public void Bye() {} }", "Ready."))
        .OnExecutor(Next, ScriptedRouter.Create("class Usage { }", "Done."))
        .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Finished."));

    [Fact]
    public async Task Startup_preserves_writes_without_dispatch_and_chat_restarts_only_remaining_work()
    {
        await using var h = await CreateAsync();
        var session = ChatSessionKey.New();
        var id = await PartialAsync(h, session, ThreadSource.Dashboard);
        var unrelated = new ThreadRun { Status = ThreadStatus.Completed, Prompt = "Unrelated", ProjectId = h.ProjectId };
        var prior = (await h.LoadThreadAsync(id)).Tasks.Single(t => t.TaskKey == "T1");
        await using (var db = await h.CreateDbAsync())
        {
            var interrupted = await db.Threads.Include(t => t.Tasks).SingleAsync(t => t.Id == id);
            interrupted.Status = ThreadStatus.Executing;
            interrupted.CompletedAt = null;
            interrupted.Tasks.Single(t => t.TaskKey == "T2").Status = ThreadTaskStatus.Running;
            interrupted.Tasks.Single(t => t.TaskKey == "T3").Status = ThreadTaskStatus.Pending;
            db.Threads.Add(unrelated);
            db.ThreadTasks.Add(new ThreadTask { ThreadRunId = unrelated.Id, TaskKey = "X", Status = ThreadTaskStatus.Pending });
            await db.SaveChangesAsync();
        }
        var worker = ActivatorUtilities.CreateInstance<ThreadLifecycleWorker>(h.Services);
        await worker.StartAsync(default);
        await worker.StopAsync(default);
        var paused = await h.LoadThreadAsync(id);
        Assert.Equal(ThreadStatus.Cancelled, paused.Status);
        Assert.Contains("1/3", paused.Error);
        var detail = await h.Service<IThreadService>().GetDetailAsync(id);
        Assert.DoesNotContain("_recovery", detail!.PlanJson);
        Assert.Contains("Greeting", detail.PlanJson);
        Assert.Equal(2, paused.Tasks.Count(t => t.Status == ThreadTaskStatus.Cancelled));
        Assert.Equal(ThreadTaskStatus.Pending, Assert.Single((await h.LoadThreadAsync(unrelated.Id)).Tasks).Status);
        Assert.Equal("class Farewell { }", h.ReadFile(FarewellFile));
        Assert.Equal(2, h.Router.CallsTo(ScriptedAgent.Executor).Count);

        ScriptRemaining(h);
        // No anchor survived the crash: use only the exact persisted chat session.
        var command = new ThreadRequest(ThreadSource.Dashboard, "continue remaining", null, null, null, h.ProjectId, session);
        Assert.Equal(id, await h.Orchestrator.StartInBackgroundAsync(command, default));
        Assert.True(await h.Service<IThreadRegistry>().WaitForIdleAsync(TimeSpan.FromSeconds(8), default));
        var resumed = await h.LoadThreadAsync(id);
        Assert.Equal(ThreadStatus.Completed, resumed.Status);
        Assert.All(resumed.Tasks, t => Assert.Equal(ThreadTaskStatus.Succeeded, t.Status));
        var kept = resumed.Tasks.Single(t => t.TaskKey == "T1");
        Assert.Equal((prior.Id, prior.CompletedAt, prior.Diff), (kept.Id, kept.CompletedAt, kept.Diff));
        var calls = h.Router.CallsTo(ScriptedAgent.Executor);
        Assert.Equal(4, calls.Count);
        Assert.Contains("Greeting: Halo", calls[2].LastUser);
        Assert.Contains("The greeting is ready.", calls[2].LastUser);
        Assert.Contains("Ready.", calls[3].LastUser);
        Assert.Single(h.Router.CallsTo(ScriptedAgent.Planner));
        Assert.Contains("class Usage", h.ReadFile(Next));
    }

    [Theory]
    [InlineData(GreeterFile)]
    [InlineData(FarewellFile)]
    [InlineData(Next)]
    [InlineData(Reference)]
    [InlineData(".aithread/project.json")]
    public async Task Refuses_changed_completed_pending_new_or_context_files_before_any_retry(string file)
    {
        await using var h = await CreateAsync();
        var id = await PartialAsync(h, "same");
        var changed = file == GreeterFile ? Greeter : "external edit";
        h.Project.Write(file, changed);
        await Assert.ThrowsAsync<AppValidationException>(() => h.RetryAsync(id));
        Assert.Equal(changed.ReplaceLineEndings("\n"), h.ReadFile(file));
        Assert.Equal(2, h.Router.CallsTo(ScriptedAgent.Executor).Count);
        Assert.Equal(0, (await h.LoadThreadAsync(id)).RetryCount);
        Assert.False(h.Service<IThreadRegistry>().IsRunning(id));
    }

    [Theory]
    [InlineData("contract")]
    [InlineData("permissions")]
    [InlineData("project")]
    [InlineData("dependency")]
    [InlineData("row")]
    [InlineData("unfinished write")]
    [InlineData("missing journal")]
    [InlineData("missing checkpoint")]
    public async Task Refuses_inconsistent_plan_identity_or_write_history(string change)
    {
        await using var h = await CreateAsync();
        var id = await PartialAsync(h, "same");
        await using (var db = await h.CreateDbAsync())
        {
            var row = await db.Threads.Include(t => t.Tasks).SingleAsync(t => t.Id == id);
            var plan = JsonNode.Parse(row.PlanJson!)!.AsObject();
            switch (change)
            {
                case "contract": plan["contract"]![0]!["value"] = "Changed"; break;
                case "permissions": plan["outsideFolders"] = new JsonArray(Path.GetTempPath()); break;
                case "project": (await db.Projects.SingleAsync(p => p.Id == h.ProjectId)).ProjectKey = "other"; break;
                case "dependency": plan["tasks"]![1]!["dependsOn"] = new JsonArray("unknown"); break;
                case "row": row.Tasks.Single(t => t.TaskKey == "T2").DependsOn = null; break;
                case "unfinished write": row.Tasks.Single(t => t.TaskKey == "T1").Status = ThreadTaskStatus.Cancelled; break;
                case "missing journal": db.ThreadFileSnapshots.Remove(await db.ThreadFileSnapshots.SingleAsync(s => s.ThreadRunId == id)); break;
                case "missing checkpoint": plan.Remove("_recovery"); break;
            }
            row.PlanJson = plan.ToJsonString();
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<AppValidationException>(() => h.RetryAsync(id));
        Assert.Equal(2, h.Router.CallsTo(ScriptedAgent.Executor).Count);
        Assert.Equal("class Farewell { }", h.ReadFile(FarewellFile));
    }

    [Fact]
    public async Task Backup_uses_only_the_configured_fallback_and_does_not_change_routing()
    {
        await using var h = await CreateAsync();
        var id = await PartialAsync(h, "same");
        var backup = await h.AddNodeAsync(NodeRole.Executor, "reserved", isActive: false);
        var active = Assert.Single(await h.Nodes.GetActiveAsync(NodeRole.Executor));
        await h.Nodes.SetFallbackForRoleAsync(active.Id, backup.Id);
        ScriptRemaining(h);
        var (result, _) = await h.RunAsync("ulangi cadangan", ThreadSource.ClaudeCode, "same");
        Assert.Equal(id, result.ThreadId);
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal(["reserved", "reserved"], h.Router.CallsTo(ScriptedAgent.Executor).Skip(2).Select(c => c.Model));
        Assert.Equal(active.Id, Assert.Single(await h.Nodes.GetActiveAsync(NodeRole.Executor)).Id);
    }

    [Fact]
    public async Task Missing_backup_never_silently_uses_an_unrelated_executor()
    {
        await using var h = await CreateAsync();
        var id = await PartialAsync(h, "same");
        await h.AddNodeAsync(NodeRole.Executor, "unrelated");
        var (result, _) = await h.RunAsync("retry backup", ThreadSource.ClaudeCode, "same");
        Assert.Equal(id, result.ThreadId);
        Assert.Equal(ThreadStatus.Failed, result.Status);
        Assert.Equal(2, h.Router.CallsTo(ScriptedAgent.Executor).Count);
        Assert.Equal(0, (await h.LoadThreadAsync(id)).RetryCount);
    }

    [Fact]
    public async Task Stop_keeps_completed_files_and_existing_guarded_rollback_still_works()
    {
        await using var h = await CreateAsync();
        var id = await PartialAsync(h, "same");
        var (stopped, _) = await h.RunAsync("berhenti simpan", ThreadSource.ClaudeCode, "same");
        Assert.Equal(id, stopped.ThreadId);
        Assert.Equal(ThreadStatus.Cancelled, (await h.LoadThreadAsync(id)).Status);
        Assert.Equal(2, h.Router.CallsTo(ScriptedAgent.Executor).Count);
        Assert.Contains(HalloLine, h.ReadFile(GreeterFile));
        Assert.True((await h.Rollback.PreviewAsync(id))!.CanRollback);
        await h.Rollback.RollbackAsync(id);
        Assert.Contains(HelloLine, h.ReadFile(GreeterFile));
        await Assert.ThrowsAsync<AppValidationException>(() => h.RetryAsync(id));
    }

    [Fact]
    public async Task Retry_verification_cannot_expand_writes_to_a_file_outside_the_checkpoint()
    {
        await using var h = await CreateAsync();
        var id = await PartialAsync(h, "same");
        await h.AddNodeAsync(NodeRole.Reviewer, "reviewer");
        ScriptRemaining(h);
        h.Router.On(ScriptedAgent.Reviewer, ScriptedRouter.Text("""
            {"approved":false,"issues":[{"file":"src/Words.cs","problem":"Missing method","fix":"Add it"}]}
            """));
        await h.RetryAsync(id);
        var thread = await h.LoadThreadAsync(id);
        Assert.Contains(thread.Tasks, t => t.FilePath == Reference && t.Status == ThreadTaskStatus.Failed);
        Assert.DoesNotContain(h.Router.CallsTo(ScriptedAgent.Executor), c => c.LastUser.Contains("Target file: " + Reference));
        Assert.Equal("class Words { }", h.ReadFile(Reference));
    }

    [Fact]
    public async Task An_unanswered_outside_write_permission_is_never_an_executable_plan_after_restart()
    {
        await using var h = await CreateAsync();
        using var outside = new TempWorkspace();
        var path = outside.Write("src/Outside.cs", Greeter).Replace('\\', '/');
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan
        {
            Summary = "Change another project.", Tasks = [Step("T1", path, "Edit Hello().")]
        }));
        var (waiting, _) = await h.RunAsync("Ganti sapaan proyek lain", ThreadSource.ClaudeCode, "outside");
        Assert.Equal(ThreadStatus.AwaitingInput, waiting.Status);
        var startup = ActivatorUtilities.CreateInstance<ThreadLifecycleWorker>(h.Services);
        await startup.StartAsync(default);
        await startup.StopAsync(default);
        await Assert.ThrowsAsync<AppValidationException>(() => h.RetryAsync(waiting.ThreadId));
        Assert.Empty(h.Router.CallsTo(ScriptedAgent.Executor));
        Assert.Equal(Greeter, File.ReadAllText(path));
        Assert.Empty(await h.Service<IApprovalService>().ListAsync(h.ProjectId));
    }

    [Fact]
    public async Task Early_batch_does_not_adopt_a_developer_edit_as_a_new_baseline_after_a_planner_pause()
    {
        await using var h = await OrchestrationHarness.CreateAsync(s => s.EarlyExecution = true);
        h.Project.Write(GreeterFile, Greeter);
        await h.AddStandardNodesAsync();
        h.Router.On(ScriptedAgent.Planner, h.Router.Tool(PlannerTools.CommitTasks, new
            { summary = "Change greeting", tasks = new[] { Step("T1", GreeterFile, "Edit Hello().") } }))
            .On(ScriptedAgent.Planner, h.Router.Tool(PlannerTools.AskUser, new
            { question = "Add Farewell?", options = new[] { new { label = "Yes" }, new { label = "No" } } }))
            .OnExecutor(GreeterFile, _ => throw new NineRouterException("Quota exhausted", 429))
            .On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan { Summary = "Change greeting" }))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Stopped."));
        var (waiting, _) = await h.RunAsync("Ganti sapaan", ThreadSource.ClaudeCode, "early");
        Assert.Equal(ThreadStatus.AwaitingInput, waiting.Status);
        h.Project.Write(GreeterFile, "// manual edit");
        var (done, _) = await h.RunAsync("2", ThreadSource.ClaudeCode, "early");
        Assert.Equal(waiting.ThreadId, done.ThreadId);
        await Assert.ThrowsAsync<AppValidationException>(() => h.RetryAsync(done.ThreadId));
        Assert.Single(h.Router.CallsTo(ScriptedAgent.Executor));
        Assert.Equal("// manual edit", h.ReadFile(GreeterFile));
    }

    [Fact]
    public async Task A_foreign_anchor_cannot_resume_or_stop_the_original_session()
    {
        await using var h = await CreateAsync();
        var id = await PartialAsync(h, "original");
        var request = new ThreadRequest(ThreadSource.ClaudeCode, "continue remaining", null, null, h.Project.Root,
            h.ProjectId, "different", new SessionContext(null, null, [id]));
        await h.Orchestrator.RunAsync(request, new RecordingObserver(), default);
        await h.Orchestrator.RunAsync(request with { Prompt = "stop keep" }, new RecordingObserver(), default);
        Assert.Single(h.Router.CallsTo(ScriptedAgent.Planner));
        Assert.Equal(2, h.Router.CallsTo(ScriptedAgent.Executor).Count);
        Assert.Equal(ThreadStatus.Completed, (await h.LoadThreadAsync(id)).Status);
    }

    [Theory]
    [InlineData(GreeterFile)]
    [InlineData(Reference)]
    [InlineData(FarewellFile)]
    public async Task Developer_edit_during_generation_wins_even_if_search_still_matches(string path)
    {
        await using var h = await CreateAsync();
        var id = await PartialAsync(h, "same");
        const string changed = "class Farewell { }\n// user edit";
        h.Router.OnExecutor(FarewellFile, _ =>
        {
            h.Project.Write(path, changed);
            return ScriptedRouter.Edit("class Farewell { }", "class Farewell { public void Bye() {} }", "Edit.");
        });
        var (result, _) = await h.RetryAsync(id);
        Assert.Equal(ThreadStatus.Failed, result.Status);
        Assert.Equal(changed, h.ReadFile(path));
        Assert.False(File.Exists(Path.Combine(h.Project.Root, Next)));
        if (path != FarewellFile) Assert.Equal("class Farewell { }", h.ReadFile(FarewellFile));
    }
}
