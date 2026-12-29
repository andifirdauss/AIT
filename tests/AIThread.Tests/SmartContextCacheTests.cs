using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Security;
using AIThread.Service.Workspace;
using AIThread.Service.Workspace.Structure;

namespace AIThread.Tests;

public sealed class SmartContextCacheTests
{
    private const string Source = "src/Rules.cs";

    [Fact]
    public async Task Subranges_and_a_single_hole_reproduce_the_tool_including_EOF_and_continuation()
    {
        using var project = new TempWorkspace();
        project.Write(Source, "first\r\n\r\n3| fake header\r\nfourth\r\nfifth\r\nsixth\r\nlast\r\n");
        var (context, tools) = Open(project, Guid.NewGuid(), TestSecrets.Guard());
        await Read(context, tools, 1, 3);
        await Read(context, tools, 6, 7);
        Assert.Null(context.ReuseFile(tools.Scope, Source, 1, 7));
        Assert.Equal(await tools.ReadFileAsync(Source, 2, 3), context.ReuseFile(tools.Scope, Source, 2, 3));
        var gaps = new List<(int, int)>();
        var joined = await Read(context, tools, 2, 6, gaps);
        Assert.Equal((4, 5), Assert.Single(gaps));
        Assert.Equal(await tools.ReadFileAsync(Source, 2, 6), joined.Output);
        foreach (var (from, to) in new (int?, int?)[] { (null, null), (2, 888), (-1, 0), (99, 80), (3, 3) })
            Assert.Equal(await tools.ReadFileAsync(Source, from, to), context.ReuseFile(tools.Scope, "./" + Source, from, to));
        var task = new PlanTask { Context = [new ContextRef { File = Source, StartLine = 4, EndLine = 5 }] };
        var brief = context.EvidenceBrief(tools.Scope, [task], 500);
        Assert.Contains("4| fourth", brief);
        Assert.DoesNotContain("fake header", brief);
        Assert.Empty(context.EvidenceBrief(tools.Scope, [task], brief.Length - 1));
    }

    [Fact]
    public async Task Missing_tail_is_read_only_once_and_inflight_mutation_cannot_publish_a_mixed_version()
    {
        using var project = new TempWorkspace();
        var full = project.Write(Source, "aaa\nbbb\nccc\nddd\n");
        var (context, tools) = Open(project, Guid.NewGuid(), TestSecrets.Guard());
        await Read(context, tools, 1, 2);
        var calls = new List<(int, int)>();
        var output = await context.ReadAsync(PlannerTools.ReadFile, Args(2, 4), tools.Scope,
            async () => new(await tools.ReadFileAsync(Source, 2, 4), null), default, async (from, to) =>
            {
                calls.Add((from, to));
                context.WorkspaceChanged(full);
                project.Write(Source, "new\nNEW\nCCC\nDDD\n");
                return new(await tools.ReadFileAsync(Source, from, to), null);
            });
        Assert.Equal((3, 4), Assert.Single(calls));
        Assert.Equal(await tools.ReadFileAsync(Source, 2, 4), output.Output);
        Assert.Null(context.ReuseFile(tools.Scope, Source, 1, 1));
    }

    [Fact]
    public async Task Character_and_line_limits_are_not_extended_by_cache_coverage()
    {
        using var project = new TempWorkspace();
        project.Write(Source, string.Join('\n', Enumerable.Range(1, 700)));
        var (context, tools) = Open(project, Guid.NewGuid(), TestSecrets.Guard());
        await Read(context, tools, 1, 700);
        Assert.Null(context.ReuseFile(tools.Scope, Source, 601, 601));
        Assert.Equal(await tools.ReadFileAsync(Source, 1, 700), context.ReuseFile(tools.Scope, Source, null, null));
        project.Write(Source, new string('a', 25_000) + "\nnot returned\n");
        var clipped = await Read(context, tools, 1, 2);
        Assert.Contains("output truncated", clipped.Output);
        Assert.Null(context.ReuseFile(tools.Scope, Source, 2, 2));
        Assert.Null(context.ReuseFile(tools.Scope, Source, 1, 1));
    }

    [Fact]
    public async Task Only_the_same_session_source_project_clone_key_and_vault_can_reuse_current_evidence()
    {
        using var project = new TempWorkspace();
        using var clone = new TempWorkspace();
        var full = project.Write(Source, "abc\ndef\n");
        clone.Write(Source, "abc\ndef\n");
        var id = Guid.NewGuid();
        var guard = TestSecrets.Guard();
        var (first, tools) = Open(project, id, guard);
        await Read(first, tools, 1, 2);
        foreach (var (other, reader) in new[] { Open(project, id, guard, session: null), Open(project, id, guard, session: "Other"),
            Open(project, id, guard, source: ThreadSource.Telegram), Open(project, Guid.NewGuid(), guard), Open(project, id, guard, key: "new"),
            Open(clone, id, guard), Open(project, id, TestSecrets.Guard()) })
            Assert.Null(other.ReuseFile(reader.Scope, Source, 2, 2));
        var (second, next) = Open(project, id, guard);
        Assert.Equal(await tools.ReadFileAsync(Source, 2, 2), second.ReuseFile(next.Scope, Source, 2, 2));
        second.WorkspaceChanged(full);
        Assert.Null(first.ReuseFile(tools.Scope, Source, 2, 2));
        await Read(first, tools, 1, 2);
        var modified = File.GetLastWriteTimeUtc(full);
        File.WriteAllText(full, "abc\nXYZ\n");
        File.SetLastWriteTimeUtc(full, modified);
        Assert.Null(second.ReuseFile(next.Scope, Source, 2, 2));
        Assert.Contains("2| XYZ", (await Read(second, next, 2, 2)).Output);
    }

    [Fact]
    public async Task Masking_and_policy_changes_revoke_prior_results_and_disabled_masking_never_populates_a_cache()
    {
        using var project = new TempWorkspace();
        project.Write(Source, "var CustomerField = \"sample-42-ZZZ\";\n");
        var id = Guid.NewGuid();
        var guard = TestSecrets.Guard();
        var (context, tools) = Open(project, id, guard);
        await Read(context, tools, 1, 1);
        Assert.NotNull(context.ReuseFile(tools.Scope, Source, 1, 1));
        project.Write(ProjectKeyResolver.OverrideFile, """{"secrets":{"keys":["CustomerField"]}}""");
        Assert.Null(context.ReuseFile(tools.Scope, Source, 1, 1));
        var masked = await Read(context, tools, 1, 1);
        Assert.DoesNotContain("sample-42-ZZZ", masked.Output);
        Assert.Contains(SecretRules.PlaceholderPrefix, masked.Output);
        guard.Configure(false, false);
        Assert.Contains("sample-42-ZZZ", (await Read(context, tools, 1, 1)).Output);
        Assert.Null(context.ReuseFile(tools.Scope, Source, 1, 1));
        guard.Configure(true, true);
        Assert.Null(context.ReuseFile(tools.Scope, Source, 1, 1));
        await Read(context, tools, 1, 1);
        Assert.Equal(masked.Output, context.ReuseFile(tools.Scope, Source, 1, 1));
        guard.SetAllowed([Assert.Single(guard.GetSightings()).Id]);
        Assert.Null(context.ReuseFile(tools.Scope, Source, 1, 1));
        guard.SetAllowed([]);
        project.Write(ProjectKeyResolver.OverrideFile, """{"secrets":{"deny":["src/Rules.cs"]}}""");
        Assert.StartsWith("Error:", (await Read(context, tools, 1, 1)).Output);
        Assert.Null(context.ReuseFile(tools.Scope, Source, 1, 1));
    }

    [Fact]
    public async Task Preparation_uses_only_authorized_indexed_candidates_and_does_not_record_secrets_or_stale_symbols()
    {
        using var project = new TempWorkspace();
        var id = Guid.NewGuid();
        var guard = TestSecrets.Guard();
        var (context, tools) = Open(project, id, guard);
        project.Write(Source, "class Rules { void Before() { } }\n");
        project.Write("Other.cs", "class Other {}\n");
        project.Write("Ignored.cs", "class Ignored {}\n");
        project.Write("Secret.cs", "class Secret { string Password = \"NeverWarm!456\"; }\n");
        project.Write(ProjectKeyResolver.OverrideFile, """{"secrets":{"deny":["Ignored.cs"]}}""");
        var snapshot = CodeStructureScanner.Scan(project.Root, [], null, default);
        project.Write(Source, "class Rules { void NewName() { } }\n");
        var input = new PlannerInput(Request(id, project.Root), new(id, "Demo", project.Root, [], [], "shop"), [], tools.Scope,
            new("", null, null, null, true, false, 3, 1, 1, 30), Files: [Source, "Ignored.cs", "Secret.cs", "Other.cs"]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PlannerPreparation.PrepareAsync(input, context, guard, snapshot, new CancellationToken(true)));
        Assert.Null(context.ReuseFile(tools.Scope, Source, 1, 1));
        await PlannerPreparation.PrepareAsync(input, context, guard, snapshot, default);
        Assert.Equal(await tools.ReadFileAsync(Source, 1, 1), context.ReuseFile(tools.Scope, Source, 1, 1));
        var prepared = Assert.Single(tools.Scope.PreparedOutlines!.Values).Outline;
        Assert.Equal("NewName", Assert.Single(Assert.Single(prepared.Types).Members).Name);
        var references = Assert.Single(tools.Scope.PreparedReferences!.Values);
        Assert.Equal("Rules", references.Name);
        Assert.Contains("NewName", Assert.Single(references.Matches).Text);
        Assert.Null(context.ReuseFile(tools.Scope, "Other.cs", 1, 1));
        Assert.Null(context.ReuseFile(tools.Scope, "Secret.cs", 1, 1));
        Assert.Null(context.ReuseFile(tools.Scope, "Ignored.cs", 1, 1));
        Assert.Empty(guard.GetSightings());
        Assert.Equal(0, guard.GetCounters().KnownSecrets);
        var search = new SymbolSearch(tools.Scope);
        Assert.Contains("NewName", search.FindReferences("Rules"));
        project.Write(Source, "class Rules { void After() { } }\n");
        Assert.Contains("After", search.FindReferences("Rules"));
        Assert.Null(context.ReuseFile(tools.Scope, Source, 1, 1));
    }

    [Fact]
    public async Task Planner_session_hit_preserves_investigation_and_reports_only_the_requested_range()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddStandardNodesAsync();
        h.Project.Write(Source, "do not include\nrequested evidence\ndo not include\n");
        var router = h.Router;
        foreach (var (first, last) in new[] { (1, 3), (2, 2) })
            router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.ReadFile, new { path = Source, startLine = first, endLine = last }))
                .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Read.", Answer = "Done." }));
        await h.RunAsync("read the file", sessionId: "cache-session");
        var (run, _) = await h.RunAsync("read the middle line", sessionId: "cache-session");
        var thread = await h.LoadThreadAsync(run.ThreadId);
        Assert.Equal(ThreadStatus.Completed, run.Status);
        Assert.Equal(1L, ThreadBenchmark.Read(thread.BenchmarkJson)!.Workflow!.ReusedToolReads);
        var file = Assert.Single(InvestigationLog.FromJson(thread.InvestigationJson)!.Files);
        Assert.Equal(Source, file.Path);
        var output = router.CallsTo(ScriptedAgent.Planner)[3].Messages.OfType<JsonObject>()
            .Last(m => m["role"]?.GetValue<string>() == "tool")["content"]!.GetValue<string>();
        Assert.Contains("2| requested evidence", output);
        Assert.DoesNotContain("do not include", output);
    }

    [Fact]
    public async Task Anonymous_sessions_are_private_and_many_independent_reads_are_evicted()
    {
        using var project = new TempWorkspace();
        var guard = TestSecrets.Guard();
        var id = Guid.NewGuid();
        project.Write(Source, string.Join('\n', Enumerable.Range(1, 200)));
        var (first, tools) = Open(project, id, guard, session: null);
        await Read(first, tools, 1, 2);
        var (other, reader) = Open(project, id, guard, session: null);
        Assert.Null(other.ReuseFile(reader.Scope, Source, 1, 1));
        for (var i = 3; i <= 100; i++) await Read(first, tools, i, i);
        Assert.Null(first.ReuseFile(tools.Scope, Source, 1, 1));
        Assert.Equal(await tools.ReadFileAsync(Source, 99, 100), first.ReuseFile(tools.Scope, Source, 99, 100));
    }

    private static ThreadRequest Request(Guid project, string root, string? session = "chat", ThreadSource source = ThreadSource.Dashboard) =>
        new(source, "Inspect Rules", null, null, root, project, session);

    private static (WorkflowContext Context, WorkspaceTools Tools) Open(TempWorkspace project, Guid id, ISecretGuard guard,
        string? session = "chat", ThreadSource source = ThreadSource.Dashboard, string key = "shop")
    {
        var context = new WorkflowContext(id, source, session);
        var scope = new WorkspaceScope(project.Root);
        context.Bind(new(id, "Demo", project.Root, [], [], key), scope, Request(id, project.Root, session, source), guard);
        return (context, new WorkspaceTools(scope, guard));
    }

    private static JsonObject Args(int first, int last) => new() { ["path"] = Source, ["startLine"] = first, ["endLine"] = last };

    private static Task<PlannerToolOutcome> Read(WorkflowContext context, WorkspaceTools tools, int first, int last, List<(int, int)>? gaps = null) =>
        context.ReadAsync(PlannerTools.ReadFile, Args(first, last), tools.Scope, async () => new(await tools.ReadFileAsync(Source, first, last), null),
            default, async (from, to) =>
            {
                gaps?.Add((from, to));
                return new(await tools.ReadFileAsync(Source, from, to), null);
            });
}
