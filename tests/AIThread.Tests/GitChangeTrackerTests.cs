using System.Text.Json.Nodes;
using System.Diagnostics;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Cache;
using AIThread.Data.Memory;
using AIThread.Service.Git;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

// GitChangeTracker on a real repository: a thread's change followed through git (staged, committed, squash merged,
// discarded, changed again, left on another branch) by the blob id of what the thread wrote.
public class GitChangeTrackerTests
{
    private const string File1 = "src/Greeter.cs";
    private const string Original = "class Greeter { string Hello() => \"Hi\"; }\n";
    private const string Changed = "class Greeter { string Hello() => \"Halo\"; }\n";
    private const string ProjectKey = "github.com/org/demo";

    [Fact]
    public async Task Origin_names_the_branch_commit_and_author()
    {
        await using var harness = await CreateAsync();
        var head = Git(harness, "rev-parse", "HEAD");

        var origin = await harness.Service<IGitChangeTracker>().ReadOriginAsync(harness.Project.Root);

        Assert.Equal(new GitOrigin("main", head, "AIT Test <ait@test.local>"), origin);
        Assert.Null(await harness.Service<IGitChangeTracker>().ReadOriginAsync(Path.GetTempPath()));
    }

    [Fact]
    public async Task A_change_is_followed_from_the_working_tree_to_a_commit()
    {
        await using var harness = await CreateAsync();
        var threadId = await ThreadWritesAsync(harness, File1, Changed);
        var tracker = harness.Service<IGitChangeTracker>();

        Assert.Equal(1, await tracker.RefreshThreadsAsync([threadId]));
        var (thread, file) = await LoadAsync(harness, threadId);
        Assert.Equal(GitChangeState.Uncommitted, thread.GitState);
        Assert.Equal(Git(harness, "hash-object", File1), file.AfterBlob);
        Assert.NotNull(thread.GitCheckedAt);

        Git(harness, "add", File1);
        await tracker.RefreshThreadsAsync([threadId]);
        Assert.Equal(GitChangeState.Staged, (await LoadAsync(harness, threadId)).Thread.GitState);

        Git(harness, "commit", "--quiet", "-m", "Halo");
        var commit = Git(harness, "rev-parse", "HEAD");
        await tracker.RefreshThreadsAsync([threadId]);
        (thread, file) = await LoadAsync(harness, threadId);
        Assert.Equal(GitChangeState.Committed, thread.GitState);
        Assert.Equal(commit, thread.GitCommits);
        Assert.Equal(commit, file.GitCommit);

        // Nothing moved: no state change is reported.
        Assert.Equal(0, await tracker.RefreshThreadsAsync([threadId]));
    }

    [Fact]
    public async Task A_squash_merge_is_recognised_by_its_content_and_a_checkout_leaves_it_on_the_other_branch()
    {
        await using var harness = await CreateAsync();
        Git(harness, "checkout", "--quiet", "-b", "feature");
        var threadId = await ThreadWritesAsync(harness, File1, Changed);
        harness.Project.Write("src/Other.cs", "class Other { }\n");
        Git(harness, "add", "--all");
        Git(harness, "commit", "--quiet", "-m", "Halo on feature");
        var tracker = harness.Service<IGitChangeTracker>();

        Git(harness, "checkout", "--quiet", "main");
        await tracker.RefreshThreadsAsync([threadId]);
        var (thread, _) = await LoadAsync(harness, threadId);
        Assert.Equal(GitChangeState.OnOtherBranch, thread.GitState);
        Assert.Equal(Git(harness, "rev-parse", "feature"), thread.GitCommits);

        Git(harness, "merge", "--quiet", "--squash", "feature");
        Git(harness, "commit", "--quiet", "-m", "Squash feature");
        await tracker.RefreshThreadsAsync([threadId]);
        (thread, _) = await LoadAsync(harness, threadId);
        Assert.Equal(GitChangeState.Committed, thread.GitState);
        Assert.Equal(Git(harness, "rev-parse", "HEAD"), thread.GitCommits);
    }

    [Fact]
    public async Task A_discard_or_an_edit_outside_AIT_is_seen_and_the_session_brief_skips_the_discarded_change()
    {
        await using var harness = await CreateAsync();
        var discarded = await ThreadWritesAsync(harness, File1, Changed);
        var tracker = harness.Service<IGitChangeTracker>();
        await tracker.RefreshThreadsAsync([discarded]);

        Git(harness, "checkout", "--", File1);
        await tracker.RefreshThreadsAsync([discarded]);
        Assert.Equal(GitChangeState.Discarded, (await LoadAsync(harness, discarded)).Thread.GitState);

        var edited = await ThreadWritesAsync(harness, File1, Changed);
        await tracker.RefreshThreadsAsync([edited]);
        harness.Project.Write(File1, "class Greeter { string Hello() => \"Hai\"; }\n");
        await tracker.RefreshThreadsAsync([edited]);
        Assert.Equal(GitChangeState.ModifiedOutside, (await LoadAsync(harness, edited)).Thread.GitState);
    }

    [Fact]
    public async Task A_thread_records_where_it_started_and_queues_its_change_for_the_tracker()
    {
        await using var harness = await CreateAsync();
        harness.Project.Write(ThreadOrchestratorTests.GreeterFile, ThreadOrchestratorTests.Greeter);
        Git(harness, "add", "--all");
        Git(harness, "commit", "--quiet", "-m", "Greeter");
        Git(harness, "checkout", "--quiet", "-b", "feature/halo");
        var head = Git(harness, "rev-parse", "HEAD");
        await harness.AddStandardNodesAsync();
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Ganti sapaan.",
                Tasks = [ThreadOrchestratorTests.Step("T1", ThreadOrchestratorTests.GreeterFile, "Return \"Halo\" from Hello().")]
            }))
            .OnExecutor(ThreadOrchestratorTests.GreeterFile, ScriptedRouter.Edit(ThreadOrchestratorTests.HelloLine, ThreadOrchestratorTests.HalloLine, "Sapaan diganti."))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Selesai."));

        var (result, _) = await harness.RunAsync("Ganti sapaan jadi Halo");

        var thread = await harness.LoadThreadAsync(result.ThreadId);
        Assert.Equal(("feature/halo", head, "AIT Test <ait@test.local>"), (thread.GitBranch, thread.GitBaseCommit, thread.GitAuthor));
        var queued = new List<GitTrackRequest>();
        while (harness.Service<IGitChangeTracker>().Reader.TryRead(out var request)) queued.Add(request);
        Assert.Contains(new GitTrackRequest(harness.ProjectId, result.ThreadId), queued);

        await harness.Service<IGitChangeTracker>().RefreshThreadsAsync([result.ThreadId]);
        Assert.Equal(GitChangeState.Uncommitted, (await harness.LoadThreadAsync(result.ThreadId)).GitState);
    }

    [Fact]
    public async Task A_push_a_stash_a_revert_and_a_dropped_commit_are_told_apart()
    {
        await using var harness = await CreateAsync();
        using var remote = new TempWorkspace();
        GitIn(remote.Root, "init", "--bare", "--quiet", "--initial-branch=main");
        Git(harness, "remote", "add", "origin", remote.Root);
        var tracker = harness.Service<IGitChangeTracker>();

        // Stashed, then back in the working tree.
        var stashed = await ThreadWritesAsync(harness, File1, Changed);
        Git(harness, "stash", "--quiet");
        await tracker.RefreshThreadsAsync([stashed]);
        Assert.Equal(GitChangeState.Stashed, (await LoadAsync(harness, stashed)).Thread.GitState);
        Git(harness, "stash", "pop", "--quiet");
        await tracker.RefreshThreadsAsync([stashed]);
        Assert.Equal(GitChangeState.Uncommitted, (await LoadAsync(harness, stashed)).Thread.GitState);

        // Committed, then pushed.
        Git(harness, "commit", "--quiet", "-am", "Halo");
        await tracker.RefreshThreadsAsync([stashed]);
        Assert.Equal(GitChangeState.Committed, (await LoadAsync(harness, stashed)).Thread.GitState);
        Git(harness, "push", "--quiet", "origin", "main");
        await tracker.RefreshThreadsAsync([stashed]);
        Assert.Equal(GitChangeState.Pushed, (await LoadAsync(harness, stashed)).Thread.GitState);

        // Reverted in HEAD's own history: discarded, not "on another branch".
        Git(harness, "revert", "--no-edit", "HEAD");
        await tracker.RefreshThreadsAsync([stashed]);
        Assert.Equal(GitChangeState.Discarded, (await LoadAsync(harness, stashed)).Thread.GitState);

        // Committed, then dropped by a reset while no branch holds the commit.
        var dropped = await ThreadWritesAsync(harness, File1, Changed);
        Git(harness, "commit", "--quiet", "-am", "Halo again");
        await tracker.RefreshThreadsAsync([dropped]);
        Assert.Equal(GitChangeState.Committed, (await LoadAsync(harness, dropped)).Thread.GitState);
        Git(harness, "reset", "--quiet", "--hard", "HEAD~1");
        await tracker.RefreshThreadsAsync([dropped]);
        Assert.Equal(GitChangeState.Lost, (await LoadAsync(harness, dropped)).Thread.GitState);
    }

    [Fact]
    public async Task A_commit_with_the_developers_edits_on_top_is_found_by_the_threads_lines()
    {
        await using var harness = await CreateAsync();
        var threadId = await ThreadWritesAsync(harness, File1, Changed,
            $"--- a/{File1}\n+++ b/{File1}\n@@ block 1 @@\n-{Original.TrimEnd()}\n+{Changed.TrimEnd()}\n");
        harness.Project.Write(File1, "// Reviewed by the team\n" + Changed);
        var tracker = harness.Service<IGitChangeTracker>();

        await tracker.RefreshThreadsAsync([threadId]);
        Assert.Equal(GitChangeState.ModifiedOutside, (await LoadAsync(harness, threadId)).Thread.GitState);

        Git(harness, "commit", "--quiet", "-am", "Halo, reviewed");
        await tracker.RefreshThreadsAsync([threadId]);
        var (thread, file) = await LoadAsync(harness, threadId);
        Assert.Equal(GitChangeState.Committed, thread.GitState);
        Assert.True(file.GitEdited);
        Assert.Equal(Git(harness, "rev-parse", "HEAD"), file.GitCommit);
    }

    [Fact]
    public async Task Another_clone_sees_the_shared_change_on_another_branch_until_it_is_squash_merged()
    {
        await using var harness = await CreateAsync();
        using var remote = new TempWorkspace();
        using var clone = new TempWorkspace();
        GitIn(remote.Root, "init", "--bare", "--quiet", "--initial-branch=main");
        Git(harness, "remote", "add", "origin", remote.Root);
        Git(harness, "push", "--quiet", "origin", "main");
        Git(harness, "checkout", "--quiet", "-b", "feature/halo");
        var threadId = await ThreadWritesAsync(harness, File1, Changed);
        Git(harness, "commit", "--quiet", "-am", "Halo");
        Git(harness, "push", "--quiet", "origin", "feature/halo");
        var tracker = harness.Service<IGitChangeTracker>();
        await tracker.RefreshThreadsAsync([threadId]);

        // The row other developers read.
        await using (var shared = await harness.Service<AIThread.Data.Memory.LongMemoryStore>().CreateGitAsync())
        {
            var row = await shared.ThreadChanges.SingleAsync(c => c.Id == threadId);
            Assert.Equal((ProjectKey, GitChangeState.Pushed, "AIT Test <ait@test.local>"), (row.ProjectKey, row.State, row.GitAuthor));
            Assert.Contains(Git(harness, "rev-parse", "HEAD"), row.Commits);
            Assert.Contains(Git(harness, "hash-object", File1), row.Files);
        }

        // A second clone of the same repository, on main.
        GitIn(Path.GetDirectoryName(clone.Root)!, "clone", "--quiet", remote.Root, clone.Root);
        var cloneId = Guid.NewGuid();
        await using (var db = await harness.CreateDbAsync())
        {
            db.Projects.Add(new Project { Id = cloneId, Name = "Demo (clone)", RootPath = clone.Root, ProjectKey = ProjectKey });
            await db.SaveChangesAsync();
        }
        var presence = await tracker.PresenceAsync(cloneId, [threadId]);
        Assert.Equal(MemoryGitPlace.OtherBranch, presence[threadId].Place);
        Assert.Equal("not in this branch: committed on feature/halo by AIT Test", GitNotes.ForPlanner(presence[threadId]));

        GitIn(clone.Root, "merge", "--quiet", "--squash", "origin/feature/halo");
        GitIn(clone.Root, "commit", "--quiet", "-m", "Squash feature/halo");
        presence = await tracker.PresenceAsync(cloneId, [threadId]);
        Assert.Equal(MemoryGitPlace.Here, presence[threadId].Place);
        Assert.Null(GitNotes.ForPlanner(presence[threadId]));

        // The project's own clone answers from its own state.
        Assert.Equal(MemoryGitPlace.Here, (await tracker.PresenceAsync(harness.ProjectId, [threadId]))[threadId].Place);
    }

    [Fact]
    public async Task A_change_squash_merged_into_develop_is_in_dev_but_not_in_prod_and_the_wiki_follows()
    {
        await using var harness = await CreateAsync();
        using var remote = new TempWorkspace();
        GitIn(remote.Root, "init", "--bare", "--quiet", "--initial-branch=main");
        Git(harness, "remote", "add", "origin", remote.Root);
        Git(harness, "push", "--quiet", "origin", "main", "main:develop");
        Git(harness, "checkout", "--quiet", "-b", "feature/halo");
        var threadId = await ThreadWritesAsync(harness, File1, Changed);
        Git(harness, "commit", "--quiet", "-am", "Halo");
        Git(harness, "fetch", "--quiet", "origin");
        Git(harness, "checkout", "--quiet", "-b", "develop", "origin/develop");
        Git(harness, "merge", "--quiet", "--squash", "feature/halo");
        Git(harness, "commit", "--quiet", "-m", "Squash feature/halo");
        Git(harness, "push", "--quiet", "origin", "develop");
        Git(harness, "fetch", "--quiet", "origin");
        await harness.Service<IGitChangeTracker>().RefreshThreadsAsync([threadId]);

        // The working wiki: version 1 written by hand, version 2 from the thread.
        var pages = harness.Service<AIThread.Service.Interfaces.IBusinessPageStore>();
        var page = await pages.SaveAsync(new AIThread.Service.Business.BusinessPageDraft(null, ProjectKey, "Demo", "Greeter", "Sapaan", null, "Greeter",
            "Sapaan: Hi.", true, null, BusinessEditKind.Manual, "AIT Test", null, []), CancellationToken.None);
        await pages.SaveAsync(new AIThread.Service.Business.BusinessPageDraft(page.Id, ProjectKey, "Demo", "Greeter", "Sapaan", null, "Greeter",
            "Sapaan: Halo.", true, 1, BusinessEditKind.Ai, "AIT Test", null, [threadId]), CancellationToken.None);

        var environments = harness.Service<IGitEnvironmentTracker>();
        var list = await environments.SaveAsync(harness.ProjectId,
            [new SaveProjectEnvironment("dev", "origin/develop"), new SaveProjectEnvironment("prod", "origin/main", IsProduction: true)]);
        Assert.Equal(["dev", "prod"], list!.Select(e => e.Name));
        Assert.All(list!, e => Assert.True(e.RefFound));
        Assert.Equal(1, list!.Single(e => e.Name == "dev").Changes);

        Assert.Contains(threadId, await environments.ThreadsInAsync(ProjectKey, "dev"));
        Assert.DoesNotContain(threadId, await environments.ThreadsInAsync(ProjectKey, "prod"));

        var business = harness.Service<IBusinessEnvService>();
        Assert.Equal((2, "Sapaan: Halo."), (await business.GetPageAsync(page.Id, "dev")) is { } dev ? (dev.Version, dev.Content) : default);
        Assert.Equal((1, "Sapaan: Hi."), (await business.GetPageAsync(page.Id, "prod")) is { } prod ? (prod.Version, prod.Content) : default);

        var compare = await business.CompareAsync(harness.ProjectId, "dev", "prod");
        var item = Assert.Single(compare!.Pages);
        Assert.Equal(("changed", 2, 1), (item.Status, item.LeftVersion, item.RightVersion));
        Assert.Contains(item.Diff, l => l.Kind == "del" && l.Text == "Sapaan: Halo.");
        Assert.Contains(item.Diff, l => l.Kind == "add" && l.Text == "Sapaan: Hi.");
        var change = Assert.Single(compare.Changes);
        Assert.Equal((threadId, "left"), (change.ThreadId, change.Side));

        // Merged into main as well: prod follows.
        Git(harness, "checkout", "--quiet", "main");
        Git(harness, "merge", "--quiet", "--ff-only", "develop");
        Git(harness, "push", "--quiet", "origin", "main");
        Git(harness, "fetch", "--quiet", "origin");
        Assert.Equal(1, await environments.RefreshAsync(harness.ProjectId));
        Assert.Equal(2, (await business.GetPageAsync(page.Id, "prod"))!.Version);
        Assert.Equal("same", Assert.Single((await business.CompareAsync(harness.ProjectId, "dev", "prod"))!.Pages).Status);
    }

    [Fact]
    public async Task Planner_reads_working_wiki_by_default_and_never_falls_back_for_a_named_ref()
    {
        await using var harness = await CreateAsync(services =>
        {
            services.AddSingleton(_ => new RedisConnectionProvider("127.0.0.1:1", NullLogger<RedisConnectionProvider>.Instance));
            services.AddSingleton(sp => new SwitchableShortMemoryStore(sp.GetRequiredService<RedisConnectionProvider>(), "127.0.0.1:1", NullLoggerFactory.Instance));
            services.AddSingleton<IMemoryService, MemoryService>();
        });
        harness.Project.Write(".aithread/project.json", """{"key":"github.com/org/demo"}""");
        await harness.AddStandardNodesAsync();
        var pages = harness.Service<IBusinessPageStore>();
        var source = Guid.NewGuid();
        await using (var git = await harness.Service<AIThread.Data.Memory.LongMemoryStore>().CreateGitAsync())
        {
            git.ThreadChanges.Add(new ThreadChange { Id = source, ProjectKey = ProjectKey, State = GitChangeState.Lost });
            await git.SaveChangesAsync();
        }
        var draft = new AIThread.Service.Business.BusinessPageDraft(null, ProjectKey, "Demo", "Discount", "Discount", null,
            "Discount", "Old rule: 5%.", true, null, BusinessEditKind.Manual, "tester", null, []);
        var page = await pages.SaveAsync(draft, default);
        await pages.SaveAsync(draft with { Id = page.Id, Content = "New rule: 30%.", ExpectedVersion = 1, SourceThreadIds = [source] }, default);
        var other = await pages.SaveAsync(draft with { ProjectKey = "other", Content = "Private rule." }, default);
        await harness.Service<IGitEnvironmentTracker>().SaveAsync(harness.ProjectId, [new SaveProjectEnvironment("live", "main", true)]);
        var router = harness.Router;
        var ids = new[] { page.Id };
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.ReadMemory, new { ids = new[] { page.Id, other.Id } }))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ReadMemory, new JsonObject
            {
                ["ids"] = new JsonArray(JsonValue.Create(page.Id.ToString())),
                ["environment"] = null
            }))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ReadMemory, new { ids, environment = "" }))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ReadMemory, new { ids, environment = " \t" }))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ReadMemory, new { ids, environment = 42 }))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ReadMemory, new { ids = new[] { page.Id, other.Id }, environment = " production " }))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.ReadMemory, new { ids, environment = "missing" }))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Checked the rule.", Answer = "5%" }));

        using var language = AIThread.Common.Localization.Lang.Use("en");
        var (result, _) = await harness.RunAsync("What is the discount in production?");
        var responses = router.CallsTo(ScriptedAgent.Planner).Last().Messages.OfType<JsonObject>()
            .Where(m => m["role"]!.GetValue<string>() == "tool").Select(m => m["content"]!.GetValue<string>()).ToList();
        Assert.Equal(7, responses.Count);
        Assert.All(responses.Take(4), text =>
        {
            Assert.Contains("working wiki", text);
            Assert.Contains($"({page.Id}, v2)", text);
            Assert.Contains("New rule: 30%.", text);
        });
        Assert.Contains("environment must be a string or null", responses[4]);
        Assert.Contains("Old rule: 5%.", responses[5]);
        Assert.Contains("main", responses[5]);
        Assert.Contains("Unknown or ambiguous environment", responses[6]);
        Assert.DoesNotContain("5%", responses[6]);
        Assert.All(responses.Skip(4), text => Assert.DoesNotContain("30%", text));
        Assert.All(responses, text => Assert.DoesNotContain("Private rule.", text));
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        var audit = InvestigationLog.FromJson(thread.InvestigationJson)!;
        Assert.Equal([new WikiRead(page.Id, "Discount — Discount", 2), new WikiRead(page.Id, "Discount — Discount", 1, "live", "main")], audit.WikiReads);
        Assert.Equal([WikiReadFailure.NoReadableMemory, WikiReadFailure.InvalidEnvironment,
            WikiReadFailure.NoEligibleRevision, WikiReadFailure.UnknownEnvironment], audit.WikiReadFailures);
        foreach (var report in new[] { result.FinalText, thread.FinalResponse! })
        {
            Assert.Contains($"v2 · working wiki · `{page.Id}`", report);
            Assert.Contains($"v1 · `live` (`main`) · `{page.Id}`", report);
            Assert.Contains("unknown or ambiguous environment; no fallback", report);
            Assert.DoesNotContain(other.Id.ToString(), report);
            Assert.DoesNotContain("New rule: 30%.", report);
        }
    }

    [Fact]
    public async Task Every_remote_branch_is_an_environment_by_itself_and_its_wiki_is_worked_out()
    {
        await using var harness = await CreateAsync();
        using var remote = new TempWorkspace();
        GitIn(remote.Root, "init", "--bare", "--quiet", "--initial-branch=main");
        Git(harness, "remote", "add", "origin", remote.Root);
        Git(harness, "push", "--quiet", "origin", "main");
        Git(harness, "checkout", "--quiet", "-b", "feature/halo");
        var threadId = await ThreadWritesAsync(harness, File1, Changed);
        Git(harness, "commit", "--quiet", "-am", "Halo");
        Git(harness, "push", "--quiet", "origin", "feature/halo");
        Git(harness, "fetch", "--quiet", "origin");
        await harness.Service<IGitChangeTracker>().RefreshThreadsAsync([threadId]);

        var pages = harness.Service<AIThread.Service.Interfaces.IBusinessPageStore>();
        var page = await pages.SaveAsync(new AIThread.Service.Business.BusinessPageDraft(null, ProjectKey, "Demo", "Greeter", "Sapaan", null, "Greeter",
            "Sapaan: Hi.", true, null, BusinessEditKind.Manual, "AIT Test", null, []), CancellationToken.None);
        await pages.SaveAsync(new AIThread.Service.Business.BusinessPageDraft(page.Id, ProjectKey, "Demo", "Greeter", "Sapaan", null, "Greeter",
            "Sapaan: Halo.", true, 1, BusinessEditKind.Ai, "AIT Test", null, [threadId]), CancellationToken.None);

        // Nothing registered: the remote branches are the environments, named after the branch.
        var environments = harness.Service<IGitEnvironmentTracker>();
        Assert.Equal(1, await environments.RefreshAsync(harness.ProjectId));
        var list = await environments.ListAsync(harness.ProjectId);
        Assert.Equal(["feature/halo", "main"], list!.Select(e => e.Name).Order());
        Assert.All(list!, e => Assert.True(e.IsAuto && e.RefFound && e.Id == Guid.Empty));
        Assert.Contains(threadId, await environments.ThreadsInAsync(ProjectKey, "feature/halo"));
        Assert.DoesNotContain(threadId, await environments.ThreadsInAsync(ProjectKey, "main"));

        // Their wiki pages are worked out on request.
        var business = harness.Service<IBusinessEnvService>();
        Assert.Equal(2, (await business.GetPageAsync(page.Id, "feature/halo"))!.Version);
        Assert.Equal(1, (await business.GetPageAsync(page.Id, "main"))!.Version);
        Assert.Equal(1, Assert.Single((await business.GetPagesAsync(harness.ProjectId, "main"))!.Pages).Version);
        Assert.Equal("changed", Assert.Single((await business.CompareAsync(harness.ProjectId, "feature/halo", "main"))!.Pages).Status);

        // A registered environment on the same ref stands for that branch.
        list = await environments.SaveAsync(harness.ProjectId, [new SaveProjectEnvironment("prod", "origin/main", IsProduction: true)]);
        Assert.Equal(["prod", "feature/halo"], list!.Select(e => e.Name));
        Assert.Equal([false, true], list!.Select(e => e.IsAuto));
        Assert.Equal(1, (await business.GetPageAsync(page.Id, "prod"))!.Version);
    }

    [Fact]
    public async Task An_environment_name_or_ref_that_is_not_valid_is_refused()
    {
        await using var harness = await CreateAsync();
        var environments = harness.Service<IGitEnvironmentTracker>();
        await Assert.ThrowsAsync<AppValidationException>(() => environments.SaveAsync(harness.ProjectId, [new SaveProjectEnvironment("prod", "--upload-pack=x")]));
        await Assert.ThrowsAsync<AppValidationException>(() => environments.SaveAsync(harness.ProjectId, [new SaveProjectEnvironment("work", "origin/main")]));
        await Assert.ThrowsAsync<AppValidationException>(() => environments.SaveAsync(harness.ProjectId,
            [new SaveProjectEnvironment("prod", "origin/main"), new SaveProjectEnvironment("PROD", "origin/master")]));
    }

    [Fact]
    public void A_page_diff_keeps_the_changed_lines_with_some_context()
    {
        var left = string.Join('\n', Enumerable.Range(1, 20).Select(i => $"line {i}"));
        var right = left.Replace("line 10", "line ten");
        var diff = AIThread.Service.Business.TextDiff.Lines(left, right);
        Assert.Equal([("skip", "6"), ("same", "line 7"), ("same", "line 8"), ("same", "line 9"), ("del", "line 10"), ("add", "line ten"),
            ("same", "line 11"), ("same", "line 12"), ("same", "line 13"), ("skip", "7")], diff.Select(l => (l.Kind, l.Text)));
    }

    [Fact]
    public async Task A_commit_made_outside_AIT_is_summarized_once_and_the_AIT_commit_is_left_alone()
    {
        await using var harness = await CreateAsync();
        await harness.AddStandardNodesAsync();
        // The initial commit is from before commit ingest was turned on.
        GitIn(harness.Project.Root, DateTimeOffset.UtcNow.AddDays(-2), "commit", "--quiet", "--amend", "--no-edit");
        using var remote = new TempWorkspace();
        GitIn(remote.Root, "init", "--bare", "--quiet", "--initial-branch=main");
        Git(harness, "remote", "add", "origin", remote.Root);
        var threadId = await ThreadWritesAsync(harness, File1, Changed);
        Git(harness, "commit", "--quiet", "-am", "Halo (AIT)");
        await harness.Service<IGitChangeTracker>().RefreshThreadsAsync([threadId]);
        harness.Project.Write("src/Other.cs", "class Other { }\n");
        Git(harness, "add", "src/Other.cs");
        Git(harness, "commit", "--quiet", "-m", "Add Other by hand");
        var outside = Git(harness, "rev-parse", "HEAD");
        Git(harness, "push", "--quiet", "origin", "main");
        Git(harness, "fetch", "--quiet", "origin");

        harness.Router.On(ScriptedAgent.CommitExtractor, ScriptedRouter.Text("""
            {"entry": {"title": "Tambah class Other", "module": "Other", "other_modules": [], "feature": "Class `Other` tersedia.",
              "files": [{"path": "src/Other.cs", "change": "class `Other` baru"}], "validation": [], "flow": [], "notes": [], "keywords": ["Other"]}}
            """));
        var ingestor = harness.Service<ICommitIngestor>();
        Assert.Contains("belum dinyalakan", (await ingestor.RunAsync(harness.ProjectId)).Problem);
        var settings = await ingestor.SaveAsync(harness.ProjectId, new SaveCommitIngestRequest(true, "origin/main", DateTime.UtcNow.AddHours(-1), 10));
        Assert.Equal("origin/main", settings!.EffectiveRef);

        var result = await ingestor.RunAsync(harness.ProjectId);
        Assert.Equal((1, 0, 0), (result.Ingested, result.Skipped, result.Failed));
        var call = Assert.Single(harness.Router.CallsTo(ScriptedAgent.CommitExtractor));
        Assert.Contains("Add Other by hand", call.LastUser);
        Assert.Contains("+class Other { }", call.LastUser);

        Guid ingestId;
        await using (var shared = await harness.Service<AIThread.Data.Memory.LongMemoryStore>().CreateGitAsync())
        {
            var row = await shared.IngestedCommits.SingleAsync();
            Assert.Equal((outside, IngestStatus.Done), (row.Commit, row.Status));
            ingestId = row.Id;
            var change = await shared.ThreadChanges.SingleAsync(c => c.Id == ingestId);
            Assert.True(change.Ingested);
            Assert.Equal((GitChangeState.Pushed, outside, "AIT Test <ait@test.local>"), (change.State, change.Commits, change.GitAuthor));
        }
        var saved = Assert.Single(harness.Memory.Saved);
        Assert.Equal((ingestId, "Other", MemoryKind.Change), (saved.ThreadId!.Value, saved.Request.Module, saved.Request.Kind));

        // Nothing new: no model call, nothing claimed twice.
        Assert.Equal(0, (await ingestor.RunAsync(harness.ProjectId)).Ingested);
        Assert.Single(harness.Router.CallsTo(ScriptedAgent.CommitExtractor));

        // The business wiki writer of this machine reads it like a thread (after the AIT thread waiting too).
        var digests = await harness.Service<IBusinessDigestCollector>().NextBatchAsync(ProjectKey, CancellationToken.None);
        Assert.Equal([threadId, ingestId], digests.Select(d => d.ThreadId));
        Assert.Contains("made outside AIT", digests[1].Text);
    }

    private const string OtherEntry = """
        {"entry": {"title": "Tambah class Other", "module": "Other", "other_modules": [], "feature": "Class `Other` tersedia.",
          "files": [{"path": "src/Other.cs", "change": "class `Other` baru"}], "validation": [], "flow": [], "notes": [], "keywords": ["Other"]}}
        """;

    [Fact]
    public async Task A_working_branch_commit_is_in_memory_before_it_is_merged_and_its_rebase_and_squash_merge_are_not_summarized_again()
    {
        await using var harness = await CreateAsync();
        await harness.AddStandardNodesAsync();
        GitIn(harness.Project.Root, DateTimeOffset.UtcNow.AddDays(-2), "commit", "--quiet", "--amend", "--no-edit");
        using var remote = new TempWorkspace();
        GitIn(remote.Root, "init", "--bare", "--quiet", "--initial-branch=main");
        Git(harness, "remote", "add", "origin", remote.Root);
        Git(harness, "push", "--quiet", "origin", "main");
        Git(harness, "fetch", "--quiet", "origin");
        for (var i = 0; i < 3; i++) harness.Router.On(ScriptedAgent.CommitExtractor, ScriptedRouter.Text(OtherEntry));
        var ingestor = harness.Service<ICommitIngestor>();
        var settings = await ingestor.SaveAsync(harness.ProjectId, new SaveCommitIngestRequest(true, "origin/main", DateTime.UtcNow.AddHours(-1), 10));
        Assert.True(settings!.WorkingBranch);

        // Two commits made with another tool on a feature branch nobody pushed: summarized before any merge.
        Git(harness, "checkout", "--quiet", "-b", "feature/other");
        harness.Project.Write("src/Other.cs", "class Other { }\n");
        Git(harness, "add", "src/Other.cs");
        Git(harness, "commit", "--quiet", "-m", "Add Other");
        harness.Project.Write("src/Other.cs", "class Other { int X; }\n");
        Git(harness, "commit", "--quiet", "-am", "Other gets X");
        var second = Git(harness, "rev-parse", "HEAD");
        var result = await ingestor.RunAsync(harness.ProjectId);
        Assert.Equal((2, 0, 0), (result.Ingested, result.Skipped, result.Failed));
        Assert.Equal(2, harness.Router.CallsTo(ScriptedAgent.CommitExtractor).Count);
        var ids = await ChangesAsync(harness);
        Assert.Equal(2, ids.Count);
        Assert.All(ids, c => Assert.Equal(("feature/other", GitChangeState.Committed), (c.GitBranch, c.State)));
        var secondId = ids.Single(c => c.GitBaseCommit == second).Id;
        Assert.Equal("feature/other", (await ingestor.GetAsync(harness.ProjectId))!.CurrentBranch);

        // Rebased (a new id, the same patch): a copy, no model call.
        GitIn(harness.Project.Root, DateTimeOffset.UtcNow.AddMinutes(1), "commit", "--quiet", "--amend", "--no-edit");
        var rebased = Git(harness, "rev-parse", "HEAD");
        Assert.NotEqual(second, rebased);
        Assert.Equal(0, (await ingestor.RunAsync(harness.ProjectId)).Ingested);
        Assert.Equal(2, harness.Router.CallsTo(ScriptedAgent.CommitExtractor).Count);
        Assert.Contains(rebased, (await ChangesAsync(harness)).Single(c => c.Id == secondId).Commits);

        // Squash merged into main and pushed: the squash commit stands for both, nothing summarized twice.
        Git(harness, "checkout", "--quiet", "main");
        Git(harness, "merge", "--quiet", "--squash", "feature/other");
        Git(harness, "commit", "--quiet", "-m", "Squash feature/other");
        var squash = Git(harness, "rev-parse", "HEAD");
        Git(harness, "push", "--quiet", "origin", "main");
        Git(harness, "fetch", "--quiet", "origin");
        Assert.Equal(0, (await ingestor.RunAsync(harness.ProjectId)).Ingested);
        Assert.Equal(2, harness.Router.CallsTo(ScriptedAgent.CommitExtractor).Count);
        await using (var shared = await harness.Service<AIThread.Data.Memory.LongMemoryStore>().CreateGitAsync())
        {
            var notes = await shared.IngestedCommits.Where(c => c.Note != null).Select(c => c.Note!).ToListAsync();
            Assert.Contains(notes, n => n.StartsWith("copy of ", StringComparison.Ordinal));
            Assert.Contains("squash of 2 commit(s)", notes);
        }

        // The branch deleted: the memory stays, its change is pushed in the squash commit.
        Git(harness, "branch", "--quiet", "-D", "feature/other");
        await ingestor.RunAsync(harness.ProjectId);
        ids = await ChangesAsync(harness);
        Assert.All(ids, c => Assert.Contains(squash, c.Commits));
        Assert.All(ids, c => Assert.Equal(GitChangeState.Pushed, c.State));
        var presence = await harness.Service<IGitChangeTracker>().PresenceAsync(harness.ProjectId, ids.Select(c => c.Id).ToList());
        Assert.All(ids, c => Assert.Equal(MemoryGitPlace.Here, presence[c.Id].Place));

        // A working-branch commit thrown away with its branch: lost, the planner leaves its memory out.
        Git(harness, "checkout", "--quiet", "-b", "feature/drop");
        harness.Project.Write("src/Drop.cs", "class Drop { }\n");
        Git(harness, "add", "src/Drop.cs");
        Git(harness, "commit", "--quiet", "-m", "Add Drop");
        var drop = Git(harness, "rev-parse", "HEAD");
        Assert.Equal(1, (await ingestor.RunAsync(harness.ProjectId)).Ingested);
        Git(harness, "checkout", "--quiet", "main");
        Git(harness, "branch", "--quiet", "-D", "feature/drop");
        await ingestor.RunAsync(harness.ProjectId);
        var dropped = (await ChangesAsync(harness)).Single(c => c.GitBaseCommit == drop);
        Assert.Equal(GitChangeState.Lost, dropped.State);
        Assert.Equal(MemoryGitPlace.Gone, (await harness.Service<IGitChangeTracker>().PresenceAsync(harness.ProjectId, [dropped.Id]))[dropped.Id].Place);
    }

    [Fact]
    public async Task While_commit_ingest_is_off_the_card_counts_the_commits_memory_does_not_know()
    {
        await using var harness = await CreateAsync();
        GitIn(harness.Project.Root, DateTimeOffset.UtcNow.AddDays(-40), "commit", "--quiet", "--amend", "--no-edit");
        using var remote = new TempWorkspace();
        GitIn(remote.Root, "init", "--bare", "--quiet", "--initial-branch=main");
        Git(harness, "remote", "add", "origin", remote.Root);
        // An AIT thread's commit is known, a commit by hand is not.
        var threadId = await ThreadWritesAsync(harness, File1, Changed);
        Git(harness, "commit", "--quiet", "-am", "Halo (AIT)");
        await harness.Service<IGitChangeTracker>().RefreshThreadsAsync([threadId]);
        harness.Project.Write("src/Other.cs", "class Other { }\n");
        Git(harness, "add", "src/Other.cs");
        Git(harness, "commit", "--quiet", "-m", "Add Other by hand");
        Git(harness, "push", "--quiet", "origin", "main");
        Git(harness, "fetch", "--quiet", "origin");
        Git(harness, "remote", "set-head", "origin", "main");
        // And one on the branch checked out, not pushed.
        Git(harness, "checkout", "--quiet", "-b", "feature/z");
        harness.Project.Write("src/Z.cs", "class Z { }\n");
        Git(harness, "add", "src/Z.cs");
        Git(harness, "commit", "--quiet", "-m", "Add Z");

        var ingestor = harness.Service<ICommitIngestor>();
        var off = await ingestor.GetAsync(harness.ProjectId);
        Assert.Equal(("origin/HEAD", false, 2, CommitIngestor.SuggestDays, "feature/z"), (off!.EffectiveRef, off.Enabled, off.Outside, off.OutsideDays, off.CurrentBranch));

        var on = await ingestor.SaveAsync(harness.ProjectId, new SaveCommitIngestRequest(true, null, DateTime.UtcNow.AddDays(-CommitIngestor.SuggestDays), 10, WorkingBranch: false));
        Assert.Null(on!.Outside);
        Assert.False(on.WorkingBranch);
    }

    [Fact]
    public async Task The_planner_brief_lists_the_uncommitted_files_no_AIT_thread_wrote()
    {
        await using var harness = await CreateAsync();
        harness.Project.Write("src/Lib.cs", "class Lib { }\n");
        Git(harness, "add", "src/Lib.cs");
        Git(harness, "commit", "--quiet", "-m", "Lib");
        await ThreadWritesAsync(harness, File1, Changed);
        harness.Project.Write("src/Lib.cs", "class Lib { int Y; }\n");
        harness.Project.Write("src/Hand.cs", "class Hand\n{ }\n");
        harness.Project.Write("config/secrets.json", "{ \"token\": \"abc\" }\n");
        var tracker = harness.Service<IGitChangeTracker>();

        // What the AIT thread left is AIT's; the hand edits and the new file are not; a credential file is never listed.
        var changes = await tracker.OutsideChangesAsync(harness.ProjectId);
        Assert.Equal([("src/Hand.cs", "new", 2, (int?)null, false), ("src/Lib.cs", "modified", 1, 1, false)],
            changes.Files.Select(f => (f.Path, f.Status, f.Added, f.Removed, f.AfterAit)));

        // Edited by hand after the thread: listed again, with the note.
        harness.Project.Write(File1, "class Greeter { string Hello() => \"Hai\"; }\n");
        changes = await tracker.OutsideChangesAsync(harness.ProjectId);
        Assert.Contains(changes.Files, f => f is { Path: File1, Status: "modified", AfterAit: true });
        var brief = OutsideChanges.Brief(changes);
        Assert.Contains("# Uncommitted changes made outside AIT", brief);
        Assert.Contains("- src/Hand.cs (new, +2)", brief);
        Assert.Contains("- src/Greeter.cs (modified, +1 -1, edited after an AIT thread wrote it)", brief);
        Assert.DoesNotContain("secrets.json", brief);

        // Not a repository: nothing, no failure.
        await using (var db = await harness.CreateDbAsync())
            await db.Projects.Where(p => p.Id == harness.ProjectId).ExecuteUpdateAsync(p => p.SetProperty(x => x.RootPath, Path.GetTempPath()));
        Assert.Equal(0, (await tracker.OutsideChangesAsync(harness.ProjectId)).Total);
    }

    private static async Task<List<ThreadChange>> ChangesAsync(OrchestrationHarness harness)
    {
        await using var shared = await harness.Service<AIThread.Data.Memory.LongMemoryStore>().CreateGitAsync();
        return await shared.ThreadChanges.AsNoTracking().Where(c => c.Ingested).ToListAsync();
    }

    [Fact]
    public async Task Benchmark_matches_only_equivalent_clean_inputs_and_keeps_unchecked_changes_out_of_the_rate()
    {
        await using var harness = await CreateAsync();
        await harness.AddStandardNodesAsync();
        var router = harness.Router;
        const string request = "Update both screens";
        const string api = "Controllers/SaleController.cs", ui = "Views/Sale.cshtml";
        foreach (var file in new[] { api, ui }) harness.Project.Write(file, "old\n");
        Git(harness, "add", "--all");
        Git(harness, "commit", "--quiet", "-m", "Screens");

        async Task<Guid> Run(string prompt)
        {
            router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Update both files.", Tasks = [ThreadOrchestratorTests.Step("T1", api, "Edit API"), ThreadOrchestratorTests.Step("T2", ui, "Edit UI")]
            })).OnExecutor(api, ScriptedRouter.Edit("old", "new", "API"))
                .OnExecutor(ui, ScriptedRouter.Edit("old", "new", "UI"))
                .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Done"));
            var (result, _) = await harness.RunAsync(prompt);
            Assert.Equal(ThreadStatus.Completed, result.Status);
            foreach (var file in new[] { api, ui }) harness.Project.Write(file, "old\n");
            return result.ThreadId;
        }

        var first = await Run(request);
        await using (var db = await harness.CreateDbAsync())
            await db.Nodes.Where(n => n.Role == NodeRole.Executor).ExecuteUpdateAsync(s => s.SetProperty(n => n.Model, "different"));
        var second = await Run(request);
        await Run("Different input");
        harness.Project.Write(File1, Changed);
        await Run(request);
        var calls = router.Calls.Count;
        var report = await harness.Benchmark.GetChangesAsync();
        Assert.Equal(calls, router.Calls.Count);
        Assert.Equal((4, 2), (report.Samples, report.Unmatched));
        var comparison = Assert.Single(report.Comparisons);
        Assert.Equal("apiUi", comparison.Kind);
        Assert.Equal(2, comparison.Configurations.Count);
        Assert.Equal([second, first], comparison.Configurations.SelectMany(c => c.ThreadIds));
        Assert.All(comparison.Configurations, c =>
        {
            Assert.Equal((0, 0, 1), (c.PassedFirst, c.Checked, c.Unchecked));
            Assert.Equal(2, Assert.Single(c.Usage, u => u.Role == NodeRole.Executor).Replies);
        });
    }

    [Fact]
    public void A_thread_takes_the_least_advanced_state_of_the_files_it_still_has()
    {
        Assert.Equal((GitChangeState?)null, GitChangeTracker.Summarize([(null, null)]).State);
        Assert.Equal(GitChangeState.Discarded, GitChangeTracker.Summarize([(GitChangeState.Discarded, null), (GitChangeState.Discarded, null)]).State);
        Assert.Equal(GitChangeState.Staged,
            GitChangeTracker.Summarize([(GitChangeState.Committed, "a"), (GitChangeState.Staged, null), (GitChangeState.Discarded, null)]).State);
        Assert.Equal(GitChangeState.ModifiedOutside, GitChangeTracker.Summarize([(GitChangeState.Committed, "a"), (GitChangeState.ModifiedOutside, null)]).State);
        Assert.Equal(GitChangeState.Committed, GitChangeTracker.Summarize([(GitChangeState.Committed, "a"), (GitChangeState.OnOtherBranch, "b")]).State);
        var other = GitChangeTracker.Summarize([(GitChangeState.OnOtherBranch, "b"), (GitChangeState.Discarded, null)]);
        Assert.Equal(GitChangeState.OnOtherBranch, other.State);
        Assert.Equal(["b"], other.Commits);
        Assert.Equal(GitChangeState.Committed, GitChangeTracker.Summarize([(GitChangeState.Pushed, "a"), (GitChangeState.Committed, "b")]).State);
        Assert.Equal(GitChangeState.Stashed, GitChangeTracker.Summarize([(GitChangeState.Stashed, null), (GitChangeState.OnOtherBranch, "b")]).State);
        Assert.Equal(GitChangeState.Lost, GitChangeTracker.Summarize([(GitChangeState.Lost, "a"), (GitChangeState.Discarded, null)]).State);
    }

    [Fact]
    public async Task Gitignored_sql_output_is_downloadable_after_rollback()
    {
        await using var harness = await CreateAsync();
        harness.Project.Write(".gitignore", "*.sql\n");
        const string path = "scripts/report.sql";
        var id = await ThreadWritesAsync(harness, path, "select N'laporan';\r\n");
        Assert.Equal(path, Git(harness, "check-ignore", path));
        var full = Path.Combine(harness.Project.Root, path);
        var written = await File.ReadAllBytesAsync(full);
        await harness.Rollback.RollbackAsync(id);
        Assert.False(File.Exists(full));

        var artifacts = harness.Service<IThreadArtifacts>();
        var version = Assert.Single((await artifacts.ListAsync(id)).Versions);
        Assert.Equal(path, version.FilePath);
        await using var backup = await artifacts.OpenAsync(id, version.VersionId);
        Assert.NotNull(backup);
        using var copy = new MemoryStream();
        await backup.CopyToAsync(copy);
        Assert.Equal(written, copy.ToArray());
    }

    private static async Task<OrchestrationHarness> CreateAsync(Action<IServiceCollection>? configureServices = null)
    {
        var harness = await OrchestrationHarness.CreateAsync(configureServices: configureServices);
        Git(harness, "init", "--initial-branch=main", "--quiet");
        await using (var db = await harness.CreateDbAsync())
            await db.Projects.Where(p => p.Id == harness.ProjectId).ExecuteUpdateAsync(p => p.SetProperty(x => x.ProjectKey, ProjectKey));
        Git(harness, "config", "user.name", "AIT Test");
        Git(harness, "config", "user.email", "ait@test.local");
        Git(harness, "config", "commit.gpgsign", "false");
        Git(harness, "config", "core.autocrlf", "false");
        harness.Project.Write(File1, Original);
        Git(harness, "add", "--all");
        Git(harness, "commit", "--quiet", "-m", "Initial");
        return harness;
    }

    // A finished thread that wrote one file through the file journal, as the executor does; diff = its task's diff.
    private static async Task<Guid> ThreadWritesAsync(OrchestrationHarness harness, string path, string content, string? diff = null)
    {
        var origin = await harness.Service<IGitChangeTracker>().ReadOriginAsync(harness.Project.Root);
        var thread = new ThreadRun
        {
            ProjectId = harness.ProjectId, Prompt = "Ganti sapaan", Status = ThreadStatus.Completed, CompletedAt = DateTime.UtcNow,
            GitBranch = origin?.Branch, GitBaseCommit = origin?.Commit, GitAuthor = origin?.Author
        };
        await using (var db = await harness.CreateDbAsync())
        {
            db.Threads.Add(thread);
            if (diff is not null)
                db.ThreadTasks.Add(new ThreadTask
                {
                    ThreadRunId = thread.Id, TaskKey = "T1", Title = "Halo", FilePath = path, Status = ThreadTaskStatus.Succeeded, Diff = diff
                });
            await db.SaveChangesAsync();
        }

        var journal = new FileJournal(harness.Service<IDbContextFactory<AIThread.Data.Context.AIThreadDbContext>>(), thread.Id,
            new WorkspaceScope(harness.Project.Root), harness.Service<IThreadArtifacts>());
        var fullPath = Path.Combine(harness.Project.Root, path.Replace('/', Path.DirectorySeparatorChar));
        await journal.BeforeWriteAsync(fullPath);
        harness.Project.Write(path, content);
        await journal.AfterWriteAsync(fullPath);
        return thread.Id;
    }

    private static async Task<(ThreadRun Thread, ThreadFileSnapshot File)> LoadAsync(OrchestrationHarness harness, Guid threadId)
    {
        await using var db = await harness.CreateDbAsync();
        var thread = await db.Threads.AsNoTracking().SingleAsync(t => t.Id == threadId);
        var file = await db.ThreadFileSnapshots.AsNoTracking().SingleAsync(s => s.ThreadRunId == threadId);
        return (thread, file);
    }

    private static string Git(OrchestrationHarness harness, params string[] arguments) => GitIn(harness.Project.Root, arguments);

    // Fixed identity and no signing or line ending conversion, whatever the machine's git config says.
    private static string GitIn(string directory, params string[] arguments) => GitIn(directory, null, arguments);

    // date: the author and committer date of a commit made by the call.
    private static string GitIn(string directory, DateTimeOffset? date, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        string[] config = ["-c", "user.name=AIT Test", "-c", "user.email=ait@test.local", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false"];
        foreach (var argument in config.Concat(arguments)) startInfo.ArgumentList.Add(argument);
        if (date is { } when)
        {
            startInfo.Environment["GIT_AUTHOR_DATE"] = when.ToString("yyyy-MM-ddTHH:mm:sszzz");
            startInfo.Environment["GIT_COMMITTER_DATE"] = when.ToString("yyyy-MM-ddTHH:mm:sszzz");
        }

        using var process = Process.Start(startInfo)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)} failed: {error.Result}");
        return output.Trim();
    }
}
