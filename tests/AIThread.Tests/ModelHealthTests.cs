using System.Net;
using System.Text;
using AIThread.Common.Enums;
using AIThread.Data.Messaging;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.Extensions.DependencyInjection;

namespace AIThread.Tests;

public class ModelHealthTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static Task<ChatCompletionResult> Ok() => Task.FromResult(ScriptedRouter.Text("pong"));
    private static Task<NineRouterException> Fail(IModelHealth health, string model, NineRouterException error) =>
        Assert.ThrowsAsync<NineRouterException>(() => health.ExecuteAsync(model, false, () => throw error, default));

    [Theory]
    [InlineData(408)]
    [InlineData(503)]
    public async Task Repeated_failures_pause_then_only_one_probe_runs(int code)
    {
        var clock = new Clock();
        IModelHealth health = new ModelHealth(clock);
        await health.ExecuteAsync("m", false, Ok, default);
        await Fail(health, "m", new("failed", code));
        Assert.False(health.IsBlocked("m"));
        await Fail(health, "m", new("failed", code));
        Assert.True(health.IsBlocked("m"));
        Assert.Equal(clock.Now, health.Get("m").LastSuccess);
        Assert.False(health.IsBlocked("other"));
        clock.Now += TimeSpan.FromMinutes(1);
        var response = new TaskCompletionSource<ChatCompletionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = health.ExecuteAsync("m", false, () => response.Task, default);
        Assert.Equal("checking", health.Get("m").Status);
        Assert.True((await Assert.ThrowsAsync<NineRouterException>(() => health.ExecuteAsync("m", true, Ok, default))).IsHealthBlocked);
        Assert.Equal(2, health.Get("m").ConsecutiveFailures);
        response.SetResult(await Ok());
        await pending;
        var outcome = health.Get("m");
        Assert.Equal(("healthy", 0, clock.Now), (outcome.Status, outcome.ConsecutiveFailures, outcome.LastSuccess!.Value));
    }

    [Fact]
    public async Task Retry_after_is_respected_even_by_manual_tests_and_cancellation_releases_the_probe()
    {
        var clock = new Clock();
        IModelHealth health = new ModelHealth(clock);
        await Fail(health, "m", new("too busy", 429, retryAfter: TimeSpan.FromMinutes(5)));
        clock.Now += TimeSpan.FromMinutes(4);
        var denied = await Assert.ThrowsAsync<NineRouterException>(() => health.ExecuteAsync("m", true, Ok, default));
        Assert.True(denied.IsHealthBlocked);
        Assert.False(denied.IsTransient);
        clock.Now += TimeSpan.FromMinutes(1);
        await Assert.ThrowsAsync<OperationCanceledException>(() => health.ExecuteAsync("m", false, () => throw new OperationCanceledException(), default));
        Assert.Equal("ready", health.Get("m").Status);
        Assert.Equal(1, health.Get("m").ConsecutiveFailures);
        await health.ExecuteAsync("m", false, Ok, default);
        Assert.Equal("healthy", health.Get("m").Status);
    }

    [Fact]
    public async Task Bad_input_and_old_parallel_replies_cannot_change_a_login_hold()
    {
        IModelHealth health = new ModelHealth(new Clock());
        await Fail(health, "m", new("bad input", 400));
        Assert.Equal(0, health.Get("m").ConsecutiveFailures);
        var response = new TaskCompletionSource<ChatCompletionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = health.ExecuteAsync("m", false, () => response.Task, default);
        await Fail(health, "m", new("redact-me", 503) { IsProviderLoginRequired = true });
        response.SetResult(await Ok());
        await pending;
        Assert.DoesNotContain("redact-me", System.Text.Json.JsonSerializer.Serialize(health.Snapshot()));
        Assert.Equal("login", health.Get("m").Status);
        await Assert.ThrowsAsync<NineRouterException>(() => health.ExecuteAsync("m", true, () => throw new NineRouterException("busy", 503), default));
        Assert.True(health.IsBlocked("m"));
        await health.ExecuteAsync("m", true, Ok, default);
        Assert.False(health.IsBlocked("m"));
    }

    [Fact]
    public async Task A_paused_model_is_skipped_before_building_the_prompt_and_uses_only_the_configured_fallback()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var backup = await harness.AddNodeAsync(NodeRole.Planner, "backup", isActive: false);
        var main = await harness.AddNodeAsync(NodeRole.Planner, "blocked", fallbackNodeId: backup.Id);
        var health = harness.Service<IModelHealth>();
        await Fail(health, "blocked", new("limited", 429));
        harness.Router.On(ScriptedAgent.Other, ScriptedRouter.Text("backup result"));
        var reply = await harness.Service<INodeCaller>().ChatAsync(main, node =>
        {
            Assert.Equal(backup.Id, node.Id);
            return Task.FromResult(new ChatCompletionRequest { Model = node.Model, Messages = [ChatMessages.User("Hello")] });
        }, default);
        Assert.Equal("backup result", reply.Result.Content);
        Assert.Equal("backup", Assert.Single(harness.Router.Calls).Model);
    }

    [Fact]
    public async Task Saving_new_router_credentials_does_not_reset_a_cli_login_failure()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var health = harness.Service<IModelHealth>();
        await Fail(health, "router-model", new("key rejected", 401));
        await Fail(health, "cli:claude:model", new("login", 401) { IsProviderLoginRequired = true });
        Assert.False(Assert.Throws<NineRouterException>(() => health.ThrowIfBlocked("router-model")).IsModelUnavailable);
        await harness.Service<ISettingService>().UpdateRouterAsync("http://localhost:20128", "updated-key");
        Assert.False(health.IsBlocked("router-model"));
        Assert.True(health.IsBlocked("cli:claude:model"));
    }

    [Fact]
    public async Task Background_login_failure_suppresses_the_next_chat_until_a_node_test_succeeds()
    {
        var fake = new Replies();
        await using var harness = await OrchestrationHarness.CreateAsync(s => s.BusinessMemoryModel = "shared", services =>
        {
            services.AddSingleton<IHttpClientFactory>(fake);
            services.AddSingleton<INineRouterService, NineRouterService>();
        });
        var node = await harness.AddNodeAsync(NodeRole.Planner, "shared");
        var router = harness.Service<INineRouterService>();
        var request = new ChatCompletionRequest { Model = "shared", Messages = [ChatMessages.User("test")] };
        using var events = harness.Service<IEventBus>().Subscribe(e => e.Type == "node.health");
        var failure = await Assert.ThrowsAsync<NineRouterException>(() => router.ChatAsync(request));
        Assert.True(failure.IsProviderLoginRequired);
        Assert.True(events.Reader.TryRead(out _));
        Assert.True((await Assert.ThrowsAsync<NineRouterException>(() => router.ChatAsync(request))).IsHealthBlocked);
        Assert.Equal(1, fake.Calls);
        Assert.True((await harness.Nodes.TestBackgroundAsync("wiki")).Success);
        Assert.True((await harness.Nodes.TestAsync(node.Id)).Success);
        Assert.Equal("pong", (await router.ChatAsync(request)).Content);
        await Assert.ThrowsAsync<AppValidationException>(() => harness.Nodes.TestBackgroundAsync("unconfigured"));
        Assert.Equal(4, fake.Calls);
    }

    private sealed class Replies : HttpMessageHandler, IHttpClientFactory
    {
        public int Calls { get; private set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = ++Calls == 1
                    ? new StringContent("data: {\"error\":{\"message\":\"Invalid API key\",\"code\":503}}\n\n", Encoding.UTF8, "text/event-stream")
                    : new StringContent("""{"choices":[{"message":{"content":"pong"},"finish_reason":"stop"}]}""", Encoding.UTF8, "application/json")
            });
    }
}
