using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Business;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Workspace;
using AIThread.UI.Hosting.Chat;
using Microsoft.EntityFrameworkCore;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public sealed class TeamActivityTests
{
    private const string Key = "github.com/org/feature";
    private const string Session = "shared-checkout";
    private const string OtherFile = "src/Other.cs";
    private const string AfterFile = "src/After.cs";

    private static async Task<TeamActivity> Peer(OrchestrationHarness h, string file = GreeterFile, string? key = null)
    {
        var peer = new TeamActivity
        {
            ProjectKey = key ?? Key, Developer = "Andi", Branch = "feature", ExpiresAt = DateTime.UtcNow.AddMinutes(1),
            TargetsJson = JsonSerializer.Serialize(new[] { new TeamTarget(file, "Hello") })
        };
        await using var db = await h.Service<LongMemoryStore>().CreateGitAsync();
        db.TeamActivities.Add(peer);
        await db.SaveChangesAsync(default);
        return peer;
    }

    private static async Task<OrchestrationHarness> CreateTeamAsync()
    {
        var h = await CreateAsync();
        await h.Service<IProjectService>().SetKeyAsync(h.ProjectId, Key);
        return h;
    }

    private static ThreadPlan Plan() => new() { Summary = "Change greeting", Tasks = [Step("T1", GreeterFile, "Edit Hello()") ] };

    [Fact]
    public async Task Shared_work_advertises_only_relative_paths_and_symbols_and_expires_even_without_cleanup()
    {
        using var temp = new TempWorkspace();
        await using var first = await CreateTeamAsync();
        await using var second = await CreateTeamAsync();
        var shared = new MemoryStoreConnection(MemoryStoreProvider.Sqlite, Database: Path.Combine(temp.Root, "shared.db"), Options: "Pooling=False");
        // The pre-upgrade external store has Git history but no activity or deployment tables.
        second.Service<LongMemoryStore>().Configure(shared);
        await using (var legacy = await second.Service<LongMemoryStore>().CreateGitAsync())
        {
            var context = Assert.IsType<GitTrackingDbContext>(legacy);
            await context.Database.ExecuteSqlRawAsync("DROP TABLE TeamActivities; DROP TABLE DeploymentEvents;");
        }
        first.Service<LongMemoryStore>().Configure(shared);
        second.Service<LongMemoryStore>().Configure(shared);
        await first.Service<IGitEnvironmentTracker>().SaveAsync(first.ProjectId, [new SaveProjectEnvironment("prod", "origin/main", true)]);
        await first.Service<IDeploymentService>().ReportAsync(first.ProjectId, new("prod", "build1", new string('b', 40), "1.0", "deployed", "CI", "2025-01-01T00:00:00Z"));
        Assert.Equal("1.0", Assert.Single((await second.Service<IDeploymentService>().GetAsync(second.ProjectId))!.Environments).LastConfirmed!.Version);
        var service = first.Service<ITeamActivityService>();
        var other = second.Service<ITeamActivityService>();
        var project = (await first.Service<IProjectService>().GetContextAsync(first.ProjectId))!;
        var thread = new ThreadRun { ProjectId = first.ProjectId, GitBranch = "develop", Prompt = "not shared" };
        var recorder = new ThreadRecorder(first.Service<IDbContextFactory<AIThreadDbContext>>(), first.Service<IEventBus>(),
            first.Service<IActivityLogService>(), thread);
        var scope = new WorkspaceScope(project.RootPath);
        await using (var lease = service.Start(project, scope, recorder, "Budi"))
        {
            var tasks = new List<PlanTask> { Step("T1", GreeterFile, "Change Hello() without exposing this instruction"),
                Step("T2", "../outside.cs", "Outside"), Step("T3", ".env", "Environment"), Step("T4", "credentials.json", "Protected"),
                new() { File = OtherFile, Action = PlanTask.Move, To = AfterFile } };
            Assert.Empty(await service.AnnounceAsync(lease, tasks, default));
            var list = await other.ListAsync(second.ProjectId, default);
            Assert.True(list!.Shared);
            var active = Assert.Single(list.Active);
            Assert.Equal("Budi", active.Developer);
            Assert.Equal("Hello", Assert.Single(active.Targets, t => t.Path == GreeterFile).Symbol);
            Assert.Contains(active.Targets, t => t.Path == AfterFile);
            var json = JsonSerializer.Serialize(active);
            Assert.DoesNotContain("outside.cs", json);
            Assert.DoesNotContain(".env", json);
            Assert.DoesNotContain("credentials.json", json);
            Assert.DoesNotContain("instruction", json);
            Assert.DoesNotContain("not shared", json);
            Assert.DoesNotContain("aithread-tests", json);
            Assert.Empty(await service.AnnounceAsync(lease, tasks, default));
        }
        Assert.Empty((await other.ListAsync(second.ProjectId, default))!.Active);
        await Peer(first, key: "other");
        var expired = await Peer(first);
        await using var db = await first.Service<LongMemoryStore>().CreateGitAsync();
        await db.TeamActivities.Where(a => a.Id == expired.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ExpiresAt, DateTime.UtcNow.AddMinutes(-1)));
        Assert.Empty((await other.ListAsync(second.ProjectId, default))!.Active);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("deny", false)]
    [InlineData("tunggu", true)]
    public async Task Conflict_defers_even_early_batches_and_resumes_without_replanning(string choice, bool changed)
    {
        await using var h = await CreateTeamAsync();
        var peer = await Peer(h, "SRC/Greeter.cs");
        var router = h.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.CommitTasks, new { summary = "Change greeting", tasks = Plan().Tasks }))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Change greeting" }))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Done"))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Done"));
        var (paused, response) = await h.RunAsync("Edit the greeting", ThreadSource.ClaudeCode, Session);
        Assert.Equal(ThreadStatus.AwaitingInput, paused.Status);
        Assert.Contains("Andi", response.Final);
        Assert.Contains("Hello", response.Final);
        Assert.Contains("Andi", router.CallsTo(ScriptedAgent.Planner)[0].LastUser);
        Assert.Empty(router.CallsTo(ScriptedAgent.Executor));
        Assert.Equal(Greeter.ReplaceLineEndings("\n"), h.ReadFile(GreeterFile));
        Assert.Single((await h.Service<ITeamActivityService>().ListAsync(h.ProjectId, default))!.Active);
        var approval = h.Service<IPendingQuestionStore>().Find(paused.ThreadId)!.Question.Approval!.Request.ToDto(false);
        Assert.False(approval.AllowAlways);
        Assert.False(approval.AllowIndependent);
        Assert.Equal(ApprovalDecision.WaitForTeam, ChatRenderer.ApprovalOptions(approval)[0].Decision);
        await Assert.ThrowsAsync<AppValidationException>(() => h.Orchestrator.ApproveInBackgroundAsync(paused.ThreadId, ApprovalDecision.Always, default));
        if (choice == "tunggu")
        {
            await using var db = await h.CreateDbAsync();
            await db.TeamActivities.Where(a => a.Id == peer.Id).ExecuteDeleteAsync();
        }
        var (done, _) = await h.RunAsync(choice, ThreadSource.ClaudeCode, Session);
        Assert.Equal(paused.ThreadId, done.ThreadId);
        Assert.Equal(changed ? ThreadStatus.Completed : ThreadStatus.Cancelled, done.Status);
        Assert.Equal(changed, h.ReadFile(GreeterFile).Contains(HalloLine));
        Assert.Equal(2, router.CallsTo(ScriptedAgent.Planner).Count);
    }

    [Fact]
    public async Task Approval_for_one_peer_does_not_cover_a_new_collision()
    {
        await using var h = await CreateTeamAsync();
        await Peer(h);
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(Plan()));
        var (first, _) = await h.RunAsync("Change greeting", ThreadSource.ClaudeCode, Session);
        Assert.Equal(ThreadStatus.AwaitingInput, first.Status);
        await Peer(h);
        var (second, _) = await h.RunAsync("1", ThreadSource.ClaudeCode, Session);
        Assert.Equal(ThreadStatus.AwaitingInput, second.Status);
        Assert.Equal(2, h.Service<IPendingQuestionStore>().Find(second.ThreadId)!.Question.Approval!.Request.Items.Count);
        Assert.Empty(h.Router.CallsTo(ScriptedAgent.Executor));
    }

    [Fact]
    public async Task Independent_work_preserves_dependencies_and_does_not_run_twice()
    {
        await using var h = await CreateTeamAsync();
        await Peer(h);
        var plan = Plan();
        plan.Tasks.Add(Step("T2", OtherFile, "Create unrelated", "create"));
        plan.Tasks.Add(Step("T3", AfterFile, "Depends on T1", "create", "T1"));
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(plan))
            .OnExecutor(OtherFile, ScriptedRouter.Create("class Other {}", "Other"))
            .OnExecutor(AfterFile, ScriptedRouter.Create("class After {}", "After"))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Done"));
        var (first, _) = await h.RunAsync("Edit the greeting and add classes", ThreadSource.ClaudeCode, Session);
        Assert.Equal(ThreadStatus.AwaitingInput, first.Status);
        // An expired peer does not turn consent for independent work into consent for the entire plan.
        await using (var db = await h.CreateDbAsync()) await db.TeamActivities.ExecuteDeleteAsync();
        var (second, _) = await h.RunAsync("8", ThreadSource.ClaudeCode, Session);
        Assert.Equal(ThreadStatus.AwaitingInput, second.Status);
        Assert.Equal(Greeter.ReplaceLineEndings("\n"), h.ReadFile(GreeterFile));
        Assert.Contains("Other", h.ReadFile(OtherFile));
        Assert.False(File.Exists(Path.Combine(h.Project.Root, AfterFile)));
        Assert.False(h.Service<IPendingQuestionStore>().Find(first.ThreadId)!.Question.Approval!.Request.AllowIndependent);
        var (third, _) = await h.RunAsync("continue", ThreadSource.ClaudeCode, Session);
        Assert.Equal(ThreadStatus.Completed, third.Status);
        Assert.Contains(HalloLine, h.ReadFile(GreeterFile));
        Assert.Contains("After", h.ReadFile(AfterFile));
        var thread = await h.LoadThreadAsync(first.ThreadId);
        Assert.Equal(3, thread.Tasks.Count);
        Assert.All(thread.Tasks, t => Assert.Equal(ThreadTaskStatus.Succeeded, t.Status));
        Assert.Single(h.Router.CallsTo(ScriptedAgent.Planner));
    }

    [Fact]
    public async Task Clean_checkout_requires_explicit_branch_choice_and_never_commits_or_pushes()
    {
        await using var h = await CreateTeamAsync();
        async Task<string> Git(params string[] args)
        {
            var result = await GitProcess.RunAsync(h.Project.Root, args, default);
            Assert.True(result.Ok, result.Error);
            return result.Output.Trim();
        }
        await Git("init", "-b", "main");
        await Git("add", "src/Greeter.cs");
        await Git("-c", "user.name=Test", "-c", "user.email=qa@example.test", "-c", "commit.gpgsign=false", "commit", "-m", "base");
        var head = await Git("rev-parse", "HEAD");
        await Peer(h);
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(Plan()))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed")).On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Done"));
        var (first, _) = await h.RunAsync("Change the greeting", ThreadSource.ClaudeCode, Session);
        var branch = h.Service<IPendingQuestionStore>().Find(first.ThreadId)!.Question.Approval!.Request.SeparateBranch;
        Assert.StartsWith("ait/team-", branch);
        Assert.Equal("main", await Git("branch", "--show-current"));
        h.Project.Write("pending.txt", "not committed");
        var (blocked, _) = await h.RunAsync("9", ThreadSource.ClaudeCode, Session);
        Assert.Equal(ThreadStatus.AwaitingInput, blocked.Status);
        Assert.Null(h.Service<IPendingQuestionStore>().Find(first.ThreadId)!.Question.Approval!.Request.SeparateBranch);
        Assert.Equal("main", await Git("branch", "--show-current"));
        File.Delete(Path.Combine(h.Project.Root, "pending.txt"));
        var (again, _) = await h.RunAsync("always", ThreadSource.ClaudeCode, Session);
        Assert.Equal(ThreadStatus.AwaitingInput, again.Status);
        Assert.Empty(h.Router.CallsTo(ScriptedAgent.Executor));
        var (done, _) = await h.RunAsync("9", ThreadSource.ClaudeCode, Session);
        Assert.Equal(ThreadStatus.Completed, done.Status);
        Assert.Equal(branch, await Git("branch", "--show-current"));
        Assert.Equal(head, await Git("rev-parse", "HEAD"));
        Assert.Equal(branch, (await h.LoadThreadAsync(first.ThreadId)).GitBranch);
    }

    [Fact]
    public async Task Planner_sees_rule_test_links_and_deployment_failures_as_separate_evidence()
    {
        await using var h = await CreateTeamAsync();
        await h.Service<IBusinessPageStore>().SaveAsync(new BusinessPageDraft(null, Key, "Demo", "Orders", "Orders", null, "Orders",
            "1. **BR-PO-01** — Manager approval required. UT-0001", true, null, BusinessEditKind.Manual, "QA", null, []), default);
        await h.Service<IGitEnvironmentTracker>().SaveAsync(h.ProjectId, [new SaveProjectEnvironment("prod", "origin/main", true)]);
        await h.Service<IDeploymentService>().ReportAsync(h.ProjectId, new ReportDeploymentRequest("prod", "release-1", new string('a', 40),
            "2.0", "failed", "CI", "2025-01-01T00:00:00Z"));
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan { Summary = "Review", Answer = "Unconfirmed" }));
        var (result, _) = await h.RunAsync("Is business rule BR-PO-01 in production?");
        Assert.Equal(ThreadStatus.Completed, result.Status);
        var brief = Assert.Single(h.Router.CallsTo(ScriptedAgent.Planner)).LastUser;
        Assert.Contains("Manager approval required", brief);
        Assert.Contains("last confirmed: unknown", brief);
        Assert.Contains("failed 2.0", brief);
    }
}
