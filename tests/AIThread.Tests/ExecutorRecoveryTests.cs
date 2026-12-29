using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Workspace;
using Microsoft.EntityFrameworkCore;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public sealed class ExecutorRecoveryTests
{
    [Fact]
    public async Task Prepared_edit_uses_journal_and_no_model_or_attempt()
    {
        await using var h = await CreateAsync(addNodes: false);
        var node = await h.AddNodeAsync(NodeRole.Executor, "executor");
        var thread = new ThreadRun { ProjectId = h.ProjectId, Prompt = "Change greeting" };
        await using var db = await h.CreateDbAsync();
        db.Threads.Add(thread);
        await db.SaveChangesAsync();
        var path = Path.Combine(h.Project.Root, GreeterFile);
        var original = await File.ReadAllBytesAsync(path);
        var job = Job(h, node) with
        {
            Journal = new FileJournal(h.Service<IDbContextFactory<AIThreadDbContext>>(), thread.Id,
                new WorkspaceScope(h.Project.Root), h.Service<IThreadArtifacts>()),
            PreparedState = await TextFileIo.ReadAsync(path),
            PreparedReply = ScriptedRouter.Edit(HelloLine, HalloLine, "Changed").Content,
            OnAttempt = _ => throw new InvalidOperationException("Unnecessary model attempt")
        };

        var outcome = await h.Service<IExecutorAgent>().ExecuteAsync(job, default);

        Assert.True(outcome.Success);
        Assert.True(job.UsedPreparedReply);
        Assert.Equal((0, 0), (outcome.Tokens, outcome.Attempts));
        Assert.Empty(h.Router.Calls);
        Assert.Contains(HalloLine, h.ReadFile(GreeterFile));
        Assert.Contains(HalloLine, outcome.Diff);
        var snapshot = await db.ThreadFileSnapshots.SingleAsync(s => s.ThreadRunId == thread.Id);
        Assert.Equal(original, snapshot.OriginalContent);
        Assert.Equal(FileJournal.Hash(await File.ReadAllBytesAsync(path)), snapshot.AfterHash);
    }

    [Theory]
    [InlineData("stale")]
    [InlineData("unknown-secret")]
    [InlineData("incomplete")]
    [InlineData("mismatch")]
    public async Task Invalid_preparation_falls_through_to_full_budget_without_leaking_draft(string invalid)
    {
        await using var h = await CreateAsync(addNodes: false);
        var node = await h.AddNodeAsync(NodeRole.Executor, "executor");
        var draft = ScriptedRouter.Edit(HelloLine, "untrusted draft", "Prepared").Content;
        var state = await TextFileIo.ReadAsync(Path.Combine(h.Project.Root, GreeterFile));
        switch (invalid)
        {
            case "stale": h.Project.Write(GreeterFile, Greeter + "// concurrent edit\n"); break;
            case "unknown-secret": draft = ScriptedRouter.Edit(HelloLine, "{{AIT_SECRET:Password:0123456789}}", "Prepared").Content; break;
            case "incomplete": draft += "\n<<<<<<< SEARCH\nmore"; break;
            case "mismatch": draft += "\n" + ScriptedRouter.Edit("not present", "replacement", "Prepared").Content; break;
        }
        var attempts = new List<int>();
        var job = Job(h, node) with
        {
            PreparedState = state, PreparedReply = draft,
            OnAttempt = n => { attempts.Add(n); return Task.CompletedTask; }
        };
        h.Router.OnExecutor(GreeterFile, call =>
        {
            Assert.Contains(HelloLine, h.ReadFile(GreeterFile));
            Assert.DoesNotContain("untrusted draft", call.LastUser);
            if (invalid == "stale") Assert.Contains("concurrent edit", call.LastUser);
            return ScriptedRouter.Text("invalid format");
        }).OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"));

        var outcome = await h.Service<IExecutorAgent>().ExecuteAsync(job, default);

        Assert.False(job.UsedPreparedReply);
        Assert.True(outcome.Success);
        Assert.Equal((40, 2), (outcome.Tokens, outcome.Attempts));
        Assert.Equal(new[] { 1, 2 }, attempts);
        Assert.Contains(HalloLine, h.ReadFile(GreeterFile));
        Assert.Equal(node.MaxConcurrency, h.Service<INodeConcurrencyLimiter>().Available(node));
    }

    [Fact]
    public async Task Prepared_work_never_grants_a_write_outside_scope()
    {
        await using var h = await CreateAsync(addNodes: false);
        using var sibling = new TempWorkspace();
        var target = sibling.Write(GreeterFile, Greeter);
        var node = await h.AddNodeAsync(NodeRole.Executor, "executor");
        var job = Job(h, node) with
        {
            Task = Step("T1", target, "Change greeting"), PreparedState = await TextFileIo.ReadAsync(target),
            PreparedReply = ScriptedRouter.Edit(HelloLine, HalloLine, "Changed").Content
        };
        var outcome = await h.Service<IExecutorAgent>().ExecuteAsync(job, default);
        Assert.False(outcome.Success);
        Assert.False(job.UsedPreparedReply);
        Assert.Empty(h.Router.Calls);
        Assert.Equal(Greeter, File.ReadAllText(target));
    }

    [Fact]
    public async Task Length_stop_rejects_even_a_well_formed_block()
    {
        await using var h = await CreateAsync(addNodes: false);
        var node = await h.AddNodeAsync(NodeRole.Executor, "executor");
        h.Router.OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Incomplete") with { FinishReason = "length" });
        var outcome = await h.Service<IExecutorAgent>().ExecuteAsync(Job(h, node) with { MaxRetries = 0 }, default);
        Assert.False(outcome.Success);
        Assert.Equal(Greeter.ReplaceLineEndings("\n"), h.ReadFile(GreeterFile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Truncation_resumes_only_the_unfinished_block_and_applies_atomically(bool concurrentEdit)
    {
        await using var h = await CreateAsync(addNodes: false);
        var node = await h.AddNodeAsync(NodeRole.Executor, "executor");
        const string prefix = "<<<<<<< SEARCH\nnamespace Demo;\n=======\nnamespace Example;\n>>>>>>> REPLACE\n<<<<<<< SEARCH\n";
        h.Router.OnExecutor(GreeterFile, ScriptedRouter.Text(prefix + "    public string") with { FinishReason = "length" })
            .OnExecutor(GreeterFile, call =>
            {
                Assert.Contains("unfinished block", call.LastUser);
                Assert.Equal(Greeter.ReplaceLineEndings("\n"), h.ReadFile(GreeterFile));
                if (concurrentEdit) h.Project.Write(GreeterFile, Greeter + "// concurrent edit\n");
                return ScriptedRouter.Edit(HelloLine, HalloLine, "Both changes");
            });
        var outcome = await h.Service<IExecutorAgent>().ExecuteAsync(Job(h, node), default);
        Assert.Equal(!concurrentEdit, outcome.Success);
        var file = h.ReadFile(GreeterFile);
        Assert.Contains(concurrentEdit ? HelloLine : HalloLine, file);
        Assert.Contains(concurrentEdit ? "namespace Demo;" : "namespace Example;", file);
        if (concurrentEdit) Assert.Contains("// concurrent edit", file);
    }

    [Fact]
    public async Task Missing_context_expands_only_planned_references_and_redacts_them()
    {
        await using var h = await CreateAsync(addNodes: false);
        var node = await h.AddNodeAsync(NodeRole.Executor, "executor");
        h.Project.Write("reference.txt", "visible\nhidden example\nDB_PASSWORD=secretValue321\n");
        h.Project.Write("certs/server.pem", "NEVER_INCLUDE=unrelated\n");
        var job = Job(h, node);
        job.Task.Context = [new() { File = "reference.txt", StartLine = 1, EndLine = 1 }, new() { File = "certs/server.pem" }];
        h.Router.OnExecutor(GreeterFile, ScriptedRouter.Text("I need more context"))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"));
        var outcome = await h.Service<IExecutorAgent>().ExecuteAsync(job, default);
        Assert.True(outcome.Success);
        var calls = h.Router.CallsTo(ScriptedAgent.Executor);
        Assert.DoesNotContain("hidden example", calls[0].LastUser);
        var correction = calls[1].Messages.ToJsonString();
        Assert.Contains("hidden example", correction);
        Assert.DoesNotContain("secretValue321", correction);
        Assert.DoesNotContain("NEVER_INCLUDE", correction);
    }

    [Theory]
    [InlineData(400, "context_length_exceeded", true)]
    [InlineData(400, "invalid request", false)]
    [InlineData(403, "maximum context length", false)]
    public async Task Only_explicit_context_limit_rejection_retries_compactly(int status, string message, bool retry)
    {
        await using var h = await CreateAsync(addNodes: false);
        var node = await h.AddNodeAsync(NodeRole.Executor, "executor");
        var job = Job(h, node) with { Lessons = "optional lesson\n" };
        h.Router.OnExecutor(GreeterFile, _ => throw new NineRouterException(message, status))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"));
        var outcome = await h.Service<IExecutorAgent>().ExecuteAsync(job, default);
        Assert.Equal(retry, outcome.Success);
        var calls = h.Router.CallsTo(ScriptedAgent.Executor);
        Assert.Equal(retry ? 2 : 1, calls.Count);
        Assert.Contains("optional lesson", calls[0].LastUser);
        if (retry) Assert.DoesNotContain("optional lesson", calls[1].Messages.ToJsonString());
        else Assert.Contains(HelloLine, h.ReadFile(GreeterFile));
    }

    [Fact]
    public async Task Successful_escalation_is_recalled_only_for_same_project_and_configured_node()
    {
        await using var h = await CreateAsync(addNodes: false);
        var backup = await h.AddNodeAsync(NodeRole.Executor, "backup", isActive: false);
        var primary = await h.AddNodeAsync(NodeRole.Executor, "main", fallbackNodeId: backup.Id);
        var switches = new List<NodeSwitch>();
        var executor = h.Service<IExecutorAgent>();
        var job = Job(h, primary) with { MaxRetries = 2, OnSwitch = sw => { switches.Add(sw); return Task.CompletedTask; } };
        h.Router.OnExecutor(GreeterFile, ScriptedRouter.Text("wrong format"))
            .OnExecutor(GreeterFile, ScriptedRouter.Text("do not remember this reply"))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"));
        Assert.True((await executor.ExecuteAsync(job, default)).Success);
        var change = Assert.Single(switches);
        Assert.Equal((primary.Id, backup.Id), (change.From.Id, change.To.Id));
        Assert.Null(change.Error);

        foreach (var project in new[] { h.ProjectId, Guid.NewGuid() })
        {
            h.Project.Write(GreeterFile, Greeter);
            h.Router.OnExecutor(GreeterFile, ScriptedRouter.Text("bad format"))
                .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"));
            Assert.True((await executor.ExecuteAsync(job with { ProjectId = project, MaxRetries = 1 }, default)).Success);
            Assert.DoesNotContain("do not remember this reply", h.Router.Calls[^1].Messages.ToJsonString());
        }
        Assert.Equal(["main", "main", "backup", "main", "backup", "main", "main"], h.Router.Calls.Select(c => c.Model));
    }

    [Fact]
    public void Bounded_memory_evicts_oldest_distinct_pattern()
    {
        var memory = new RecoveryMemory();
        var success = new Correction(RecoveryContext.Expanded, true);
        for (var i = 0; i < RecoveryMemory.Capacity; i++) memory.Remember(i.ToString(), success);
        memory.Remember("1", new Correction(RecoveryContext.Compact, false));
        memory.Remember("new", success);
        Assert.Null(memory.Recall("0"));
        Assert.Equal(RecoveryContext.Compact, memory.Recall("1")?.Context);
        Assert.Equal(success, memory.Recall("new"));
    }

    [Fact]
    public async Task Repeated_failures_do_not_authorize_another_role_or_apply_a_filtered_response()
    {
        await using var h = await CreateAsync(addNodes: false);
        var planner = await h.AddNodeAsync(NodeRole.Planner, "planner");
        var primary = await h.AddNodeAsync(NodeRole.Executor, "executor", fallbackNodeId: planner.Id);
        h.Router.OnExecutor(GreeterFile, ScriptedRouter.Text("not an edit"))
            .OnExecutor(GreeterFile, ScriptedRouter.Text("still not an edit"))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Rejected") with { FinishReason = "content_filter" });
        var outcome = await h.Service<IExecutorAgent>().ExecuteAsync(Job(h, primary) with { MaxRetries = 3 }, default);
        Assert.False(outcome.Success);
        Assert.Equal(["executor", "executor", "executor"], h.Router.Calls.Select(call => call.Model));
        Assert.Contains(HelloLine, h.ReadFile(GreeterFile));
    }

    [Fact]
    public async Task Concurrent_create_does_not_turn_into_an_unplanned_edit()
    {
        await using var h = await CreateAsync(addNodes: false);
        var node = await h.AddNodeAsync(NodeRole.Executor, "executor");
        var job = Job(h, node) with { Task = Step("T1", FarewellFile, "Create farewell", PlanTask.Create) };
        h.Router.OnExecutor(FarewellFile, _ =>
        {
            h.Project.Write(FarewellFile, " ");
            return ScriptedRouter.Create("class Farewell {}", "Created");
        });
        var outcome = await h.Service<IExecutorAgent>().ExecuteAsync(job, default);
        Assert.False(outcome.Success);
        Assert.Equal(1, outcome.Attempts);
        Assert.Equal(" ", h.ReadFile(FarewellFile));
    }

    [Fact]
    public async Task Cancellation_after_reply_prevents_create_and_correction()
    {
        await using var h = await CreateAsync(addNodes: false);
        using var cancel = new CancellationTokenSource();
        var node = await h.AddNodeAsync(NodeRole.Executor, "executor");
        var job = Job(h, node) with { Task = Step("T1", FarewellFile, "Create farewell", PlanTask.Create) };
        h.Router.OnExecutor(FarewellFile, _ =>
        {
            cancel.Cancel();
            return ScriptedRouter.Create("class Farewell {}", "Created");
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Service<IExecutorAgent>().ExecuteAsync(job, cancel.Token));
        Assert.False(File.Exists(Path.Combine(h.Project.Root, FarewellFile)));
        Assert.Single(h.Router.Calls);
    }

    private static ExecutorJob Job(OrchestrationHarness h, AiNode node) =>
        new(new ThreadPlan(), Step("T1", GreeterFile, "Change greeting"), new NodeSlot(node), new WorkspaceScope(h.Project.Root),
            1, _ => Task.CompletedTask, _ => Task.CompletedTask, ProjectId: h.ProjectId);
}
