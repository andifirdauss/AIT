using System.Text;
using System.Text.Json.Nodes;
using AIThread.API.Infrastructure;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Orchestration;
using AIThread.Service.Proxy;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AIThread.Tests;

public sealed class NativeCliChoiceProxyTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Choice_resumes_original_thread_and_replay_cannot_start_another(bool omp, bool stream)
    {
        await using var harness = await CreateAsync();
        var (wire, first) = await SendAsync(harness, omp, stream, Ask(), "session-a");
        var call = Call(wire, stream);
        Assert.Equal(omp ? "_ait_select" : "question", call["name"]!.GetValue<string>());
        var input = call["input"]!;
        var question = omp ? input : input["questions"]![0]!;
        Assert.Equal("Use search or filters?", question["question"]!.GetValue<string>());
        Assert.Equal(omp ? "Filters" : "2. Filters", question["options"]![1]!["label"]!.GetValue<string>());
        Assert.DoesNotContain("Reply with the option number", wire);
        Assert.Equal(ThreadStatus.AwaitingInput, first);

        var answer = Answer(call, "AIT_CHOICE_V1:{\"option\":2}", blockContent: omp);
        var (wrongSession, _) = await SendAsync(harness, omp, stream, answer, "session-b");
        Assert.Contains("choice was not applied", wrongSession, StringComparison.OrdinalIgnoreCase);
        var (mixed, _) = await SendAsync(harness, omp, stream, Answer(call, "AIT_CHOICE_V1:{\"option\":2}", extra: "scan repo"), "session-a");
        Assert.Contains("choice was not applied", mixed, StringComparison.OrdinalIgnoreCase);
        var (mismatchedTool, _) = await SendAsync(harness, !omp, stream, answer, "session-a");
        Assert.Contains("choice was not applied", mismatchedTool, StringComparison.OrdinalIgnoreCase);
        var (duplicateField, _) = await SendAsync(harness, omp, stream, Answer(call, "AIT_CHOICE_V1:{\"option\":1,\"option\":2}"), "session-a");
        Assert.Contains("choice was not applied", duplicateField, StringComparison.OrdinalIgnoreCase);
        var (cancelled, deferred) = await SendAsync(harness, omp, stream, Answer(call, "AIT_CHOICE_V1:{\"cancelled\":true}"), "session-a");
        Assert.Contains("choice was not applied", cancelled, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Use search or filters?", cancelled);
        Assert.Equal(ThreadStatus.AwaitingInput, deferred);
        Assert.Single(harness.Router.CallsTo(ScriptedAgent.Planner));

        var (completed, status) = await SendAsync(harness, omp, stream, answer, "session-a");
        Assert.Contains("Using filters.", completed);
        Assert.Equal(ThreadStatus.Completed, status);
        Assert.Contains("option 2: Filters", PlannerAnswer(harness));

        var (replay, _) = await SendAsync(harness, omp, stream, answer, "session-a");
        Assert.Contains("choice was not applied", replay, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, harness.Router.CallsTo(ScriptedAgent.Planner).Count);
        await using var db = await harness.CreateDbAsync();
        Assert.Equal("Update the catalog", (await db.Threads.SingleAsync()).Prompt);
    }

    [Theory]
    [InlineData(false, "auto")]
    [InlineData(true, "none")]
    public async Task Unsupported_wire_keeps_numbered_text(bool advertise, string mode)
    {
        await using var harness = await CreateAsync();
        var (wire, status) = await SendAsync(harness, true, false, Ask(), "session-a", advertise, mode);
        var response = JsonNode.Parse(wire)!;
        Assert.Equal("end_turn", response["stop_reason"]!.GetValue<string>());
        Assert.Contains("2. **Filters**", response["content"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(ThreadStatus.AwaitingInput, status);
    }

    [Fact]
    public async Task Cancelled_picker_can_be_answered_as_a_regular_chat_turn()
    {
        await using var harness = await CreateAsync();
        var (wire, _) = await SendAsync(harness, false, false, Ask(), "session-a");
        var messages = Answer(Call(wire, false), "AIT_CHOICE_V1:{\"cancelled\":true}");
        var (cancelled, waiting) = await SendAsync(harness, false, false, messages, "session-a");
        Assert.Equal(ThreadStatus.AwaitingInput, waiting);
        var response = JsonNode.Parse(cancelled)!;
        Assert.Equal("end_turn", response["stop_reason"]!.GetValue<string>());
        messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = response["content"]!.DeepClone() });
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = "2" });
        var (completed, status) = await SendAsync(harness, false, false, messages, "session-a");
        Assert.Contains("Using filters.", completed);
        Assert.Equal(ThreadStatus.Completed, status);
        Assert.Contains("option 2: Filters", PlannerAnswer(harness));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("scan repo")]
    public async Task Custom_answer_is_not_a_numbered_choice_or_chat_command(string input)
    {
        await using var harness = await CreateAsync();
        var (wire, _) = await SendAsync(harness, true, false, Ask(), "session-a");
        var payload = "AIT_CHOICE_V1:" + new JsonObject { ["text"] = input }.ToJsonString();
        var (_, status) = await SendAsync(harness, true, false, Answer(Call(wire, false), payload), "session-a");
        Assert.Equal(ThreadStatus.Completed, status);
        Assert.EndsWith("\n" + input, PlannerAnswer(harness));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Command_picker_requires_an_unchanged_card_and_a_second_decision_for_all_commands(bool omp)
    {
        await using var harness = await OrchestrationHarness.CreateAsync(s => s.CommandToolEnabled = true);
        await harness.AddNodeAsync(NodeRole.Planner, "planner");
        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.RunCommand, new { command = "git pull --ff-only", reason = "Sync Git" }))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Stopped", Answer = "Not pulled." }));
        Task<(string Text, ThreadStatus Status)> Send(JsonArray messages) =>
            SendAsync(harness, omp, false, messages, "permission-session", approvals: true);
        var first = Call((await Send(Ask())).Text, false);
        var input = first["input"]!;
        if (omp) Assert.True(input["approval"]!.GetValue<bool>());
        var prompt = omp ? input : input["questions"]![0]!;
        Assert.Contains("git pull --ff-only", prompt["question"]!.GetValue<string>());
        var advanced = prompt["options"]!.AsArray().Count;
        var altered = first.DeepClone().AsObject();
        altered["input"] = new JsonObject();
        Assert.Contains("choice was not applied", (await Send(Answer(altered, "AIT_CHOICE_V1:{\"option\":1}"))).Text, StringComparison.OrdinalIgnoreCase);
        var (wire, waiting) = await Send(Answer(first, $"AIT_CHOICE_V1:{{\"option\":{advanced}}}"));
        Assert.Equal(ThreadStatus.AwaitingInput, waiting);
        var second = Call(wire, false);
        Assert.NotEqual(first["id"]!.ToString(), second["id"]!.ToString());
        Assert.Contains("allow all commands", second["input"]!.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Single(router.CallsTo(ScriptedAgent.Planner));
        var (_, status) = await Send(Answer(second, "AIT_CHOICE_V1:{\"option\":1}"));
        Assert.Equal(ThreadStatus.Completed, status);
        Assert.Contains("did not allow this command", PlannerAnswer(harness));
    }

    private static async Task<OrchestrationHarness> CreateAsync()
    {
        var harness = await OrchestrationHarness.CreateAsync(s => s.PlannerCanAsk = true);
        await harness.AddNodeAsync(NodeRole.Planner, "planner");
        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.AskUser, new
        {
            question = "Use search or filters?",
            options = new[] { new { label = "Search" }, new { label = "Filters" } }
        })).On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Use filters", Answer = "Using filters." }));
        return harness;
    }

    private static string PlannerAnswer(OrchestrationHarness harness) => harness.Router.CallsTo(ScriptedAgent.Planner)[1].Messages
        .OfType<JsonObject>().Last(m => m["role"]!.GetValue<string>() == "tool")["content"]!.GetValue<string>();

    private static JsonArray Ask() => new(new JsonObject { ["role"] = "user", ["content"] = "Update the catalog" });

    private static JsonArray Answer(JsonObject call, string payload, bool blockContent = false, string? extra = null)
    {
        var content = new JsonArray(new JsonObject
        {
            ["type"] = "tool_result", ["tool_use_id"] = call["id"]!.DeepClone(),
            ["content"] = blockContent ? new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload }) : JsonValue.Create(payload)
        });
        if (extra is not null) content.Add(new JsonObject { ["type"] = "text", ["text"] = extra });
        var messages = Ask();
        messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = new JsonArray(call.DeepClone()) });
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = content });
        return messages;
    }

    private static JsonObject Call(string wire, bool stream)
    {
        if (!stream)
        {
            var response = JsonNode.Parse(wire)!;
            Assert.Equal("tool_use", response["stop_reason"]!.GetValue<string>());
            return Assert.Single(response["content"]!.AsArray().OfType<JsonObject>(), b => b["type"]!.GetValue<string>() == "tool_use");
        }
        var events = wire.Split('\n').Where(s => s.StartsWith("data: ", StringComparison.Ordinal))
            .Select(s => JsonNode.Parse(s[6..])!.AsObject()).ToArray();
        int Index(string type, int block) => Array.FindIndex(events, e => e["type"]!.GetValue<string>() == type && e["index"]?.GetValue<int>() == block);
        var start = Index("content_block_start", 1);
        var delta = Index("content_block_delta", 1);
        var stop = Index("content_block_stop", 1);
        Assert.True(Index("content_block_stop", 0) < start && start > 0 && start < delta && delta < stop);
        Assert.Equal("tool_use", Assert.Single(events, e => e["type"]!.GetValue<string>() == "message_delta")["delta"]!["stop_reason"]!.GetValue<string>());
        Assert.Equal("message_stop", events[^1]["type"]!.GetValue<string>());
        var call = events[start]["content_block"]!.AsObject();
        call["input"] = JsonNode.Parse(events[delta]["delta"]!["partial_json"]!.GetValue<string>());
        return call;
    }

    private static async Task<(string Text, ThreadStatus Status)> SendAsync(OrchestrationHarness harness, bool omp, bool stream,
        JsonArray messages, string session, bool advertise = true, string mode = "auto", bool approvals = false)
    {
        using var language = Lang.Use("en");
        var body = new JsonObject
        {
            ["model"] = "aithread", ["stream"] = stream, ["messages"] = messages.DeepClone(),
            ["tool_choice"] = new JsonObject { ["type"] = mode },
            ["tools"] = JsonNode.Parse(omp
                ? """[{"name":"_ait_select","input_schema":{"properties":{"question":{},"options":{},"language":{}}}}]"""
                : """[{"name":"question","input_schema":{"properties":{"questions":{}}}}]""")
        };
        var http = new DefaultHttpContext { RequestServices = harness.Services };
        http.Request.Method = "POST";
        if (omp) http.Request.Headers[ClaudeRequestInspector.ProjectHeader] = harness.Project.Root;
        else
        {
            http.Request.Headers[ClaudeRequestInspector.WorkingDirectoryHeader] = Uri.EscapeDataString(harness.Project.Root);
            http.Request.Headers["X-AIThread-Cwd-Encoding"] = "uri";
        }
        if (omp)
        {
            http.Request.Headers["x-claude-code-session-id"] = session;
            http.Request.Headers["x-session-id"] = "shared-cache-affinity";
        }
        else http.Request.Headers[ClaudeRequestInspector.SessionHeader] = session;
        if (advertise)
        {
            if (approvals)
            {
                http.Request.Scheme = "http";
                http.Request.Host = new HostString("127.0.0.1");
                http.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
            }
            if (omp) body["metadata"] = new JsonObject { ["aithread_choice"] = approvals ? "omp-v2" : "omp-v1" };
            else http.Request.Headers["X-AIThread-Choice"] = approvals ? "opencode-v2" : "opencode-v1";
        }
        using var request = new MemoryStream(Encoding.UTF8.GetBytes(body.ToJsonString()));
        using var response = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        http.Request.Body = request;
        http.Response.Body = response;
        await ActivatorUtilities.CreateInstance<AgentProxyHandler>(harness.Services).HandleAsync(http, new(ClientProtocol.AnthropicMessages), timeout.Token);
        var text = Encoding.UTF8.GetString(response.ToArray());
        Assert.True(http.Response.StatusCode == 200, text);
        await using var db = await harness.CreateDbAsync();
        return (text, (await db.Threads.SingleAsync(timeout.Token)).Status);
    }
}
