using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Implementations;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;

namespace AIThread.Tests;

public class PlannerQuestionsTests
{
    private static readonly PlannerQuestion Question = new("Kolom deskripsi wajib diisi?",
    [
        new QuestionOption("Opsional", "NULL di database, tanpa validasi"),
        new QuestionOption("Wajib", null)
    ]);

    [Fact]
    public void ToText_numbers_the_options_and_says_how_to_answer()
    {
        var text = Question.ToText();

        Assert.Contains("Kolom deskripsi wajib diisi?", text);
        Assert.Contains("1. **Opsional** — NULL di database, tanpa validasi", text);
        Assert.Contains("2. **Wajib**\n", text);
        Assert.Contains("nomor pilihan", text);
    }

    [Theory]
    [InlineData("2")]
    [InlineData(" 2. ")]
    [InlineData("2)")]
    public void AnswerFor_spells_out_a_chosen_option_number(string reply)
    {
        Assert.Equal("The developer chose option 2: Wajib.", Question.AnswerFor(reply));
    }

    [Theory]
    [InlineData("3")]
    [InlineData("opsional saja, maks 500 karakter")]
    public void AnswerFor_passes_other_replies_through(string reply)
    {
        var answer = Question.AnswerFor(reply);

        Assert.StartsWith("The developer replied", answer);
        Assert.EndsWith(reply, answer);
    }

    [Fact]
    public void Store_hands_the_question_to_the_next_prompt_of_the_same_session_once()
    {
        var store = new PendingQuestionStore(new ManualTime());
        var projectId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        store.Add(threadId, projectId, "session-1", Question, Conversation());

        Assert.Null(store.TryTake("other-session", projectId, out _));
        Assert.Equal(threadId, store.TryTake("session-1", projectId, out var stale)?.ThreadId);
        Assert.Null(stale);
        Assert.Null(store.TryTake("session-1", projectId, out _));
    }

    [Fact]
    public void Store_drops_a_question_of_another_project_or_past_its_lifetime_as_stale()
    {
        var time = new ManualTime();
        var store = new PendingQuestionStore(time);
        var projectId = Guid.NewGuid();
        var otherProject = store.Add(Guid.NewGuid(), projectId, "a", Question, Conversation());
        var expired = store.Add(Guid.NewGuid(), projectId, "b", Question, Conversation());

        Assert.Null(store.TryTake("a", Guid.NewGuid(), out var stale));
        Assert.Equal(otherProject.ThreadId, stale?.ThreadId);

        time.Advance(PendingQuestionStore.Lifetime + TimeSpan.FromMinutes(1));
        Assert.Null(store.TryTake("b", projectId, out stale));
        Assert.Equal(expired.ThreadId, stale?.ThreadId);
    }

    [Fact]
    public void Store_takes_expired_questions_and_removes_by_thread()
    {
        var time = new ManualTime();
        var store = new PendingQuestionStore(time);
        var projectId = Guid.NewGuid();
        var old = store.Add(Guid.NewGuid(), projectId, "old", Question, Conversation());
        time.Advance(PendingQuestionStore.Lifetime);
        var fresh = store.Add(Guid.NewGuid(), projectId, "fresh", Question, Conversation());

        Assert.Equal([old.ThreadId], store.TakeExpired().Select(q => q.ThreadId));
        Assert.True(store.Remove(fresh.ThreadId));
        Assert.False(store.Remove(fresh.ThreadId));
    }

    [Fact]
    public void Ask_user_is_offered_before_submit_plan_only_when_asking_is_possible()
    {
        var names = (bool canAsk) => PlannerTools.All(canBuild: true, canAsk).Select(t => t!["function"]!["name"]!.GetValue<string>()).ToList();

        Assert.DoesNotContain(PlannerTools.AskUser, names(false));
        var withAsk = names(true);
        Assert.Equal(PlannerTools.SubmitPlan, withAsk[^1]);
        Assert.Equal(PlannerTools.AskUser, withAsk[^2]);
    }

    [Theory]
    [InlineData("""{"prompt_tokens":1000,"prompt_tokens_details":{"cached_tokens":800}}""", 800)]
    [InlineData("""{"prompt_tokens":1000,"cache_read_input_tokens":640}""", 640)]
    [InlineData("""{"prompt_tokens":1000}""", null)]
    public void Cached_tokens_are_read_from_openai_and_translated_claude_usage(string usage, int? expected)
    {
        Assert.Equal(expected, NineRouterService.CachedTokensOf(JsonNode.Parse(usage)));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, " \t ")]
    [InlineData(0, null)]
    [InlineData(3, null)]
    [InlineData(2, "")]
    public void Invalid_native_answer_leaves_the_question_available(int? option, string? text)
    {
        var store = new PendingQuestionStore(new ManualTime());
        var project = Guid.NewGuid();
        var choice = NewChoice();
        var pending = store.Add(Guid.NewGuid(), project, "session", Question, Conversation(), choice);

        Assert.Null(store.TryTakeNative("session", project, choice.Client, choice.ToolUseId, new(option, text)));
        Assert.Null(store.TryTakeNative("session", project, choice.Client, choice.ToolUseId, new(null, new string('a', 4097))));
        Assert.Same(pending, store.FindNative("session", project, choice.Client, choice.ToolUseId));
        Assert.Same(pending, store.TryTakeNative("session", project, choice.Client, choice.ToolUseId, new(null, " 1 ")));
        Assert.Null(store.TryTakeNative("session", project, choice.Client, choice.ToolUseId, new(2, null)));
    }

    [Fact]
    public void Native_answer_must_match_session_project_client_and_current_tool_id()
    {
        var store = new PendingQuestionStore(new ManualTime());
        var project = Guid.NewGuid();
        var previous = NewChoice();
        store.Add(Guid.NewGuid(), project, "session", Question, Conversation(), previous);
        var choice = NewChoice();
        var replacement = store.Add(Guid.NewGuid(), project, "session", Question, Conversation(), choice);
        var answer = new NativeChoiceAnswer(1, null);

        Assert.Null(store.TryTakeNative("SESSION", project, choice.Client, choice.ToolUseId, answer));
        Assert.Null(store.TryTakeNative("session", Guid.NewGuid(), choice.Client, choice.ToolUseId, answer));
        Assert.Null(store.TryTakeNative("session", project, NativeChoiceClient.OpenCode, choice.ToolUseId, answer));
        Assert.Null(store.TryTakeNative("session", project, previous.Client, previous.ToolUseId, answer));
        Assert.Same(replacement, store.TryTakeNative("session", project, choice.Client, choice.ToolUseId, answer));
    }

    [Fact]
    public void Native_answer_at_expiry_leaves_cleanup_to_the_expiry_worker()
    {
        var time = new ManualTime();
        var store = new PendingQuestionStore(time);
        var project = Guid.NewGuid();
        var choice = NewChoice();
        var pending = store.Add(Guid.NewGuid(), project, "session", Question, Conversation(), choice);
        time.Advance(PendingQuestionStore.Lifetime);

        Assert.Null(store.FindNative("session", project, choice.Client, choice.ToolUseId));
        Assert.Null(store.TryTakeNative("session", project, choice.Client, choice.ToolUseId, new(1, null)));
        Assert.Same(pending, Assert.Single(store.TakeExpired()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Native_claim_loses_if_a_competing_answer_or_replacement_wins_after_lookup(bool replace)
    {
        var time = new ManualTime();
        var store = new PendingQuestionStore(time);
        var project = Guid.NewGuid();
        var choice = NewChoice();
        var replacement = NewChoice();
        var pending = store.Add(Guid.NewGuid(), project, "session", Question, Conversation(), choice);
        PendingQuestion? winner = null;

        // Interleave at the expiry check, after lookup but before the conditional remove.
        time.BeforeRead = () => winner = replace
            ? store.Add(Guid.NewGuid(), project, "session", Question, Conversation(), replacement)
            : store.TryTakeNative("session", project, choice.Client, choice.ToolUseId, new(2, null));

        Assert.Null(store.TryTakeNative("session", project, choice.Client, choice.ToolUseId, new(1, null)));
        if (replace)
        {
            Assert.NotNull(winner);
            Assert.Same(winner, store.TryTakeNative("session", project, replacement.Client, replacement.ToolUseId, new(1, null)));
        }
        else Assert.Same(pending, winner);
    }

    [Fact]
    public async Task Native_free_text_resumes_the_same_thread_without_interpreting_an_option_number()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddNodeAsync(NodeRole.Planner, "planner-model");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var router = h.Router;
        var secret = "ghp_" + new string('a', 18) + "B1c2D3e4F5g6H7i8J9";
        h.Service<ISecretGuard>().Configure(enabled: true, maskPassthrough: true);
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.AskUser, new
        {
            question = $"Which approach should we use? {secret}",
            options = new[] { new { label = secret, description = secret }, new { label = "Second", description = "Use the second approach" } }
        })).On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Answer received.", Answer = "Done." }));
        var request = new ThreadRequest(ThreadSource.ClaudeCode, "Please explain how this application works.", null, null,
            h.Project.Root, h.ProjectId, "native-service-test") { NativeChoiceClient = NativeChoiceClient.OhMyPi };
        var observer = new RecordingObserver();

        var paused = await h.Orchestrator.RunAsync(request, observer, timeout.Token);
        Assert.Equal(ThreadStatus.AwaitingInput, paused.Status);
        var choice = Assert.IsType<NativeChoicePrompt>(paused.NativeChoice);
        Assert.Equal(Lang.English, choice.Language);
        Assert.DoesNotContain(secret, choice.Question);
        Assert.DoesNotContain(secret, choice.Options[0].Label);
        Assert.DoesNotContain(secret, choice.Options[0].Description!);
        Assert.DoesNotContain("Reply with the option number", observer.Final);
        var stored = (await h.LoadThreadAsync(paused.ThreadId)).FinalResponse!;
        Assert.Contains("Reply with the option number", stored);
        Assert.DoesNotContain(secret, stored);

        var resumed = await h.Orchestrator.RunNativeAnswerAsync(request with { Prompt = string.Empty, NativeChoiceClient = null },
            choice.Client, choice.ToolUseId, new(null, " 1 "), new RecordingObserver(), timeout.Token);
        Assert.NotNull(resumed);
        Assert.Equal(paused.ThreadId, resumed.ThreadId);
        Assert.Equal(ThreadStatus.Completed, resumed.Status);
        var call = router.CallsTo(ScriptedAgent.Planner)[^1];
        var answer = call.Messages.OfType<JsonObject>().Last(m => m["role"]?.GetValue<string>() == "tool")["content"]!.GetValue<string>();
        Assert.Equal("The developer replied (it may answer your question or change the request):\n1", answer);
    }

    private static NativeChoicePrompt NewChoice() => new($"toolu_ait_{Guid.NewGuid():N}", NativeChoiceClient.OhMyPi, "id", Question.Question, Question.Options);

    private static PlannerConversation Conversation() => new([], Guid.NewGuid(), 3, 100, 0, "call_1", 1, false);

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 10, 3, 8, 0, 0, TimeSpan.Zero);

        public Action? BeforeRead { get; set; }

        public override DateTimeOffset GetUtcNow()
        {
            var callback = BeforeRead;
            BeforeRead = null;
            callback?.Invoke();
            return _now;
        }

        public void Advance(TimeSpan by) => _now += by;
    }
}
