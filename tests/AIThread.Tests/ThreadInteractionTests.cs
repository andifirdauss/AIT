using System.Text.Json.Nodes;
using AIThread.API.Controllers;
using AIThread.Common.Chat;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Messaging;
using AIThread.Service.Approvals;
using AIThread.Service.Git;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public sealed class ThreadInteractionTests
{
    private static ThreadInteractionController Controller(OrchestrationHarness h) =>
        new(h.Service<IPendingQuestionStore>(), h.Service<IPendingApprovalStore>(), h.Orchestrator);

    [Fact]
    public async Task A_workspace_answer_resumes_only_the_displayed_question_and_cannot_approve_the_next_command()
    {
        using var language = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddNodeAsync(NodeRole.Planner, "planner-model");
        var api = Controller(h);
        var router = h.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.AskUser, new
        {
            question = "Which package?",
            options = new[] { new { label = "First", description = "Stable" }, new { label = "Second", description = "Preview" } }
        })).On(ScriptedAgent.Planner, router.Tool(PlannerTools.RunCommand, new { command = "npm install", reason = "Install packages" }))
          .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Cancelled.", Answer = "No packages installed." }));
        var request = new ThreadRequest(ThreadSource.Dashboard, "Install a package", null, null, null, h.ProjectId, ChatSessionKey.New())
            { InteractiveWorkspace = true };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var paused = await h.Orchestrator.RunAsync(request, NullThreadObserver.Instance, ct);
        var id = paused.ThreadId;
        var question = Assert.IsType<ThreadInteractionDto>(api.Get(id).Data);
        Assert.Equal("Which package?", question.Question);
        Assert.Equal(["First — Stable", "Second — Preview"], question.Options);
        Assert.Null(question.Approval);
        await Assert.ThrowsAsync<AppValidationException>(() => api.Reply(id, new(question.Token, Decision: ApprovalDecision.Once), ct));
        await Assert.ThrowsAsync<AppValidationException>(() => api.Reply(id, new(question.Token, "  "), ct));
        await Assert.ThrowsAsync<AppValidationException>(() => api.Reply(id, new(question.Token, new string('a', 4097)), ct));
        await Assert.ThrowsAsync<OrchestrationException>(() => api.Reply(Guid.NewGuid(), new(question.Token, "1"), ct));

        using var approvals = h.Service<IEventBus>().Subscribe(e => e.ThreadId == id && e.Type == AppEventTypes.ApprovalRequested);
        Assert.Equal(id, (await api.Reply(id, new(question.Token, "2"), ct)).Data);
        await approvals.Reader.ReadAsync(ct);
        var next = Assert.IsType<ThreadInteractionDto>(api.Get(id).Data);
        Assert.NotEqual(question.Token, next.Token);
        Assert.False(Assert.IsType<PendingApprovalDto>(next.Approval).AfterThread);
        Assert.Contains("option 2: Second", LastToolResult(router));
        await Assert.ThrowsAsync<OrchestrationException>(() => api.Reply(id, new(question.Token, Decision: ApprovalDecision.Once), ct));
        await Assert.ThrowsAsync<AppValidationException>(() => api.Reply(id, new(next.Token, "1"), ct));
        await Assert.ThrowsAsync<AppValidationException>(() => api.Reply(id, new(next.Token, "1", ApprovalDecision.Deny), ct));
        await Assert.ThrowsAsync<AppValidationException>(() => api.Reply(id, new(next.Token, Decision: ApprovalDecision.Rehearse), ct));
        await Assert.ThrowsAsync<OrchestrationException>(() => h.Orchestrator.StartInBackgroundAsync(request with { Prompt = "1" }, ct));
        Assert.Equal(next.Token, api.Get(id).Data?.Token);

        using var updates = h.Service<IEventBus>().Subscribe(e => e.ThreadId == id && e.Type == AppEventTypes.ThreadUpdated);
        Assert.Equal(id, (await api.Reply(id, new(next.Token, Decision: ApprovalDecision.Deny), ct)).Data);
        await Assert.ThrowsAsync<OrchestrationException>(() => api.Reply(id, new(next.Token, Decision: ApprovalDecision.Deny), ct));
        await updates.Reader.ReadAsync(ct);
        Assert.True(await h.Service<IThreadRegistry>().WaitForIdleAsync(TimeSpan.FromSeconds(5), ct));
        Assert.Null(api.Get(id).Data);
        Assert.Contains("did not allow this command", LastToolResult(router));
        await using var db = await h.CreateDbAsync();
        var thread = await db.Threads.SingleAsync(ct);
        Assert.Equal(id, thread.Id);
        Assert.Equal(request.SessionId, thread.SessionId);
        Assert.Equal(ThreadStatus.Completed, thread.Status);
    }

    [Fact]
    public async Task Publishing_requires_an_offered_decision_and_never_consumes_a_chat_turn()
    {
        using var language = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        var api = Controller(h);
        var session = ChatSessionKey.New();
        var thread = new ThreadRun { ProjectId = h.ProjectId, Status = ThreadStatus.Completed, SessionId = session, FinalResponse = "Done." };
        await using (var db = await h.CreateDbAsync())
        {
            db.Threads.Add(thread);
            await db.SaveChangesAsync();
        }
        var store = h.Service<IPendingApprovalStore>();
        var approval = new ApprovalRequest([new(ApprovalKind.Push, "origin/main")], "Publish changes", AllowAlways: false);
        var pending = store.Ask(session, h.ProjectId, thread.Id, approval, new PublishJob(false, true, null, []), [thread.Id]);
        var card = Assert.IsType<ThreadInteractionDto>(api.Get(thread.Id).Data);
        Assert.True(Assert.IsType<PendingApprovalDto>(card.Approval).AfterThread);
        foreach (var decision in new[] { ApprovalDecision.Always, ApprovalDecision.AlwaysAll, ApprovalDecision.Rehearse, (ApprovalDecision)99 })
            await Assert.ThrowsAsync<AppValidationException>(() => api.Reply(thread.Id, new(card.Token, Decision: decision), default));
        var followUp = new ThreadRequest(ThreadSource.Dashboard, "1", null, null, null, h.ProjectId, session) { InteractiveWorkspace = true };
        await Assert.ThrowsAsync<OrchestrationException>(() => h.Orchestrator.StartInBackgroundAsync(followUp, default));
        Assert.Same(pending, store.Find(thread.Id));
        Assert.Equal(thread.Id, (await api.Reply(thread.Id, new(card.Token, Decision: ApprovalDecision.Deny), default)).Data);
        Assert.Null(api.Get(thread.Id).Data);
        Assert.Contains("cancelled", (await h.LoadThreadAsync(thread.Id)).FinalResponse);
        Assert.Empty(h.Router.Calls);
    }

    [Fact]
    public async Task A_non_waiting_thread_cannot_be_restarted_by_a_stale_answer()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var api = Controller(h);
        var id = Guid.NewGuid();
        var question = h.Service<IPendingQuestionStore>().Add(id, h.ProjectId, "session", new("Which package?", []),
            new([], Guid.NewGuid(), 1, 0, 0, "ask", 1, false));
        await Assert.ThrowsAsync<OrchestrationException>(() => api.Reply(id, new(question.Token, "First"), default));
        await using var db = await h.CreateDbAsync();
        Assert.False(await db.Threads.AnyAsync());
    }

    [Fact]
    public void An_identical_replacement_with_the_same_expiry_is_not_claimed_by_the_previous_reply()
    {
        var clock = new FixedTime();
        var questions = new PendingQuestionStore(clock);
        var approvals = new PendingApprovalStore(clock);
        var id = Guid.NewGuid();
        var project = Guid.NewGuid();
        var question = new PlannerQuestion("Which package?", []);
        var conversation = new PlannerConversation([], Guid.NewGuid(), 1, 0, 0, "ask", 1, false);
        var original = questions.Add(id, project, "chat", question, conversation);
        var replacement = questions.Add(id, project, "chat", question, conversation);
        Assert.False(questions.TryTake(original));
        Assert.True(questions.TryTake(replacement));
        Assert.False(questions.TryTake(replacement));

        var request = new ApprovalRequest([new(ApprovalKind.Commit, "project")], "Commit changes");
        var job = new PublishJob(true, false, "Update", []);
        Guid[] sources = [id];
        var previous = approvals.Ask("chat", project, id, request, job, sources);
        var current = approvals.Ask("chat", project, id, request, job, sources);
        Assert.False(approvals.TakeThread(previous));
        Assert.True(approvals.TakeThread(current));
        Assert.False(approvals.TakeThread(current));

        var expires = questions.Add(id, project, "chat", question, conversation);
        clock.Now += PendingQuestionStore.Lifetime;
        Assert.False(questions.TryTake(expires));
        Assert.Same(expires, Assert.Single(questions.TakeExpired()));
    }

    [Fact]
    public void A_resumed_run_remains_cancellable_when_the_paused_run_finishes_cleaning_up()
    {
        var registry = new ThreadRegistry();
        var id = Guid.NewGuid();
        using var first = registry.Register(id, default);
        using var resumed = registry.Register(id, default);
        registry.Complete(id, first);
        Assert.True(registry.Cancel(id));
        Assert.True(resumed.IsCancellationRequested);
        registry.Complete(id, resumed);
    }

    private static string LastToolResult(ScriptedRouter router) => router.CallsTo(ScriptedAgent.Planner)[^1].Messages
        .OfType<JsonObject>().Last(m => m["role"]?.GetValue<string>() == "tool")["content"]!.GetValue<string>();

    private sealed class FixedTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
