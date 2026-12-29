using System.Net;
using System.Text;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AIThread.Tests;

public class WorkflowLiveComparisonTests
{
    private static Task<WorkflowLiveDto> Run(OrchestrationHarness h, WorkflowLiveRequest request, CancellationToken ct = default) =>
        WorkflowLiveComparison.RunAsync(h.Service<IDbContextFactory<AIThreadDbContext>>(), h.Nodes, h.Service<INineRouterService>(),
            h.Service<INodeConcurrencyLimiter>(), h.Service<ISecretGuard>(), request, ct);

    private static async Task<WorkflowLiveRequest> Seed(OrchestrationHarness h, string path = "src/demo.cs",
        string original = "before", string instruction = "Change the first line.")
    {
        var a = await h.AddNodeAsync(NodeRole.Executor, "first");
        var b = await h.AddNodeAsync(NodeRole.Executor, "second");
        var thread = new ThreadRun
        {
            ProjectId = h.ProjectId, Status = ThreadStatus.Completed, CompletedAt = DateTime.UtcNow,
            Prompt = "private thread prompt", FinalResponse = "private thread answer"
        };
        await using var db = await h.CreateDbAsync();
        db.Threads.Add(thread);
        AddTask(db, thread.Id, 1, path, original, instruction);
        await db.SaveChangesAsync();
        return new(thread.Id, a.Id, b.Id, true);
    }

    private static void AddTask(AIThreadDbContext db, Guid threadId, int order, string path, string? original,
        string instruction = "Write the new content.")
    {
        db.ThreadTasks.Add(new ThreadTask
        {
            ThreadRunId = threadId, TaskKey = $"T{order}", FilePath = path, Order = order, Title = "Example task",
            Action = original == null ? PlanTask.Create : PlanTask.Edit, Status = ThreadTaskStatus.Succeeded,
            Instruction = instruction, Summary = "private task result", Diff = "private task patch"
        });
        var bytes = original == null ? null : Encoding.UTF8.GetBytes(original);
        db.ThreadFileSnapshots.Add(new ThreadFileSnapshot
        {
            ThreadRunId = threadId, FilePath = path, Existed = bytes != null, OriginalContent = bytes,
            OriginalHash = bytes == null ? null : FileJournal.Hash(bytes)
        });
    }

    [Fact]
    public async Task Both_models_receive_the_same_masked_original_not_the_checkout_or_first_answer()
    {
        using var _ = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        h.Project.Write(".aithread/project.json", """{"secrets":{"keys":["TenantMarker"]}}""");
        h.Project.Write("src/demo.cs", "uncommitted checkout");
        const string original = "\uFEFFbefore\r\nvar TenantMarker = \"localVal49!\";\r\nvar password = \"passValue21!\";";
        var request = await Seed(h, original: original, instruction: "Replace before. Preserve localVal49! and API_KEY=taskPrivate59!\nAuthorization: Bearer localAuth93");
        h.Router.OnExecutor("src/demo.cs", ScriptedRouter.Edit("before", "first private patch", "hidden", 11))
            .OnExecutor("src/demo.cs", ScriptedRouter.Edit("first private patch", "other", "private reply", 7));
        var report = await Run(h, request);

        Assert.Equal(1, report.Tasks);
        Assert.Equal(2, h.Router.Calls.Count);
        var user = h.Router.Calls[0].LastUser;
        Assert.Equal(user, h.Router.Calls[1].LastUser);
        Assert.Equal(h.Router.Calls[0].System, h.Router.Calls[1].System);
        Assert.All(h.Router.Calls, c => Assert.Null(c.Tools));
        Assert.Contains("before\nvar TenantMarker", user);
        Assert.Contains("{{AIT_SECRET:", user);
        foreach (var hidden in new[] { "uncommitted checkout", "localVal49!", "passValue21!", "taskPrivate59!", "localAuth93", "private" })
            Assert.DoesNotContain(hidden, user);
        Assert.Equal((request.FirstNodeId, 1, 0, 22L), (report.Nodes[0].NodeId, report.Nodes[0].Applicable, report.Nodes[0].Errors, report.Nodes[0].Tokens));
        Assert.Equal((request.SecondNodeId, 0, 0, 14L), (report.Nodes[1].NodeId, report.Nodes[1].Applicable, report.Nodes[1].Errors, report.Nodes[1].Tokens));
        var json = JsonSerializer.Serialize(report);
        Assert.DoesNotContain("private", json);
        Assert.DoesNotContain("demo.cs", json);
        Assert.Equal("uncommitted checkout", h.ReadFile("src/demo.cs"));
        await using var db = await h.CreateDbAsync();
        Assert.Equal(1, await db.Threads.CountAsync());
        Assert.Equal("private task patch", (await db.ThreadTasks.SingleAsync()).Diff);
        Assert.Equal(Encoding.UTF8.GetBytes(original), (await db.ThreadFileSnapshots.SingleAsync()).OriginalContent);
        Assert.False(await db.ActivityLogs.AnyAsync());
    }

    [Fact]
    public async Task No_calls_for_unconsented_invalid_or_unsafe_requests()
    {
        using var _ = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        var request = await Seed(h);
        var offline = await h.AddNodeAsync(NodeRole.Executor, "offline", isActive: false);
        var otherRole = await h.AddNodeAsync(NodeRole.Planner, "planner");
        var cli = await h.AddNodeAsync(NodeRole.Executor, "cli:codex");
        foreach (var invalid in new[]
        {
            request with { Consent = false }, request with { MaxTasks = 0 }, request with { MaxTasks = 4 },
            request with { SecondNodeId = request.FirstNodeId }, request with { SecondNodeId = offline.Id },
            request with { SecondNodeId = otherRole.Id }, request with { SecondNodeId = cli.Id },
            request with { ThreadId = Guid.NewGuid() }
        }) await Assert.ThrowsAsync<AppValidationException>(() => Run(h, invalid));

        await using var db = await h.CreateDbAsync();
        var thread = await db.Threads.SingleAsync();
        thread.Status = ThreadStatus.RolledBack;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<AppValidationException>(() => Run(h, request));
        thread.Status = ThreadStatus.Completed;
        (await db.SystemSettings.SingleAsync()).SecretMaskingEnabled = false;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<AppValidationException>(() => Run(h, request));
        Assert.Empty(h.Router.Calls);
    }

    [Fact]
    public async Task Never_substitutes_checkout_for_missing_corrupt_protected_or_cross_thread_inputs()
    {
        using var _ = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        h.Project.Write("src/demo.cs", "checkout must not be used");
        h.Project.Write(".aithread/project.json", """{"secrets":{"deny":["protected/**"]}}""");
        var request = await Seed(h);
        await using var db = await h.CreateDbAsync();
        var other = new ThreadRun { ProjectId = h.ProjectId };
        db.Threads.Add(other);
        (await db.ThreadFileSnapshots.SingleAsync()).ThreadRunId = other.Id;
        AddTask(db, request.ThreadId, 2, "../escape.cs", "outside");
        AddTask(db, request.ThreadId, 3, "protected/file.cs", "denied");
        AddTask(db, request.ThreadId, 4, "secrets.json", "credential");
        AddTask(db, request.ThreadId, 5, "binary.cs", "\0binary");
        AddTask(db, request.ThreadId, 6, "long.cs", new string('a', 32 * 1024 + 1));
        AddTask(db, request.ThreadId, 7, "tampered.cs", "original");
        await db.SaveChangesAsync();
        (await db.ThreadFileSnapshots.SingleAsync(s => s.FilePath == "tampered.cs")).OriginalContent = "tampered"u8.ToArray();
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<AppValidationException>(() => Run(h, request));
        Assert.Empty(h.Router.Calls);
    }

    [Fact]
    public async Task Caps_distinct_samples_rejects_partial_edits_noops_and_tools_and_never_executes_a_create()
    {
        using var _ = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        var request = await Seed(h);
        await using var db = await h.CreateDbAsync();
        db.ThreadTasks.Add(new ThreadTask
        {
            ThreadRunId = request.ThreadId, TaskKey = "V1-1", Order = 2, FilePath = "src/demo.cs", Instruction = "fix later input",
            Status = ThreadTaskStatus.Succeeded
        });
        AddTask(db, request.ThreadId, 3, "new.cs", null);
        AddTask(db, request.ThreadId, 4, "over-limit.cs", "skip");
        await db.SaveChangesAsync();
        h.Router.OnExecutor("src/demo.cs", ScriptedRouter.Edit("before", "before", "no change"))
            .OnExecutor("src/demo.cs", ScriptedRouter.Text(ScriptedRouter.Edit("before", "changed", "ok").Content + "\n<<<<<<< SEARCH\nunclosed"))
            .OnExecutor("new.cs", ScriptedRouter.Create("throw new Exception();", "text only"))
            .OnExecutor("new.cs", h.Router.Tool("run_command", new { command = "forbidden" }));
        var report = await Run(h, request with { MaxTasks = 2 });
        Assert.Equal(2, report.Tasks);
        Assert.Equal(4, h.Router.Calls.Count);
        Assert.Equal(1, report.Nodes[0].Applicable);
        Assert.Equal(0, report.Nodes[1].Applicable);
        Assert.All(report.Nodes, n => Assert.Equal(0, n.Errors));
        Assert.False(File.Exists(Path.Combine(h.Project.Root, "new.cs")));
    }

    [Fact]
    public async Task Removing_a_masked_secret_or_inventing_a_placeholder_is_not_an_applicable_patch()
    {
        using var _ = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        var request = await Seed(h, original: "before\nvar password = \"historical99!\";");
        h.Router.OnExecutor("src/demo.cs", call => ScriptedRouter.Edit(
            call.LastUser.Split('\n').Single(line => line.StartsWith("var password", StringComparison.Ordinal)), "var password = null;", "deleted"))
            .OnExecutor("src/demo.cs", ScriptedRouter.Edit("before", "{{AIT_SECRET:password:unknown}}", "invented"));
        var report = await Run(h, request);
        Assert.All(report.Nodes, node => Assert.Equal((0, 0), (node.Applicable, node.Errors)));
        Assert.Empty(h.Service<ISecretGuard>().GetSightings());
    }

    [Fact]
    public async Task Provider_failure_stays_private_and_cancellation_stops_more_calls_and_frees_slots()
    {
        using var _ = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        var request = await Seed(h);
        h.Router.OnExecutor("src/demo.cs", _ => throw new NineRouterException("sensitive provider text", 429))
            .OnExecutor("src/demo.cs", ScriptedRouter.Edit("before", "after", "ok"));
        var report = await Run(h, request);
        Assert.Equal(1, report.Nodes[0].Errors);
        Assert.Equal(1, report.Nodes[1].Applicable);
        Assert.DoesNotContain("sensitive provider text", JsonSerializer.Serialize(report));
        var node = (await h.Nodes.GetNodeAsync(request.FirstNodeId))!;
        var limiter = h.Service<INodeConcurrencyLimiter>();
        using var cancel = new CancellationTokenSource();
        h.Router.OnExecutor("src/demo.cs", call =>
        {
            Assert.Equal(node.MaxConcurrency - 1, limiter.Available(node));
            cancel.Cancel();
            return ScriptedRouter.Edit("before", "after", "cancelled");
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(h, request, cancel.Token));
        Assert.Equal(node.MaxConcurrency, limiter.Available(node));
        Assert.Equal(3, h.Router.Calls.Count);
    }

    [Fact]
    public async Task Live_transport_honors_a_health_hold_without_retrying_or_changing_health()
    {
        using var _ = Lang.Use("en");
        using var handler = new Unavailable();
        await using var h = await OrchestrationHarness.CreateAsync(configureServices: services =>
        {
            services.AddSingleton<IHttpClientFactory>(handler);
            services.AddSingleton<INineRouterService, NineRouterService>();
        });
        var request = await Seed(h);
        var health = h.Service<IModelHealth>();
        await Assert.ThrowsAsync<NineRouterException>(() => health.ExecuteAsync("first", false,
            () => throw new NineRouterException("login", 401), default));
        var blocked = health.Get("first");
        var available = health.Get("second");
        var report = await Run(h, request);
        Assert.All(report.Nodes, node => Assert.Equal(1, node.Errors));
        Assert.Equal(1, handler.Calls);
        Assert.Equal(blocked, health.Get("first"));
        Assert.Equal(available, health.Get("second"));
    }

    private sealed class Unavailable : HttpMessageHandler, IHttpClientFactory
    {
        public int Calls { get; private set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("""{"error":{"message":"busy"}}""", Encoding.UTF8, "application/json")
            };
            response.Headers.RetryAfter = new(TimeSpan.Zero);
            return Task.FromResult(response);
        }
    }
}
