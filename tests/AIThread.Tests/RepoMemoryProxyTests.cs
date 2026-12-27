using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Proxy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AIThread.Tests;

public class RepoMemoryProxyTests
{
    [Theory]
    [InlineData(ClientProtocol.AnthropicMessages, false, "pindai repo", "id", "Tinjau dan terbitkan")]
    [InlineData(ClientProtocol.OpenAiChat, true, "scan repo", "en", "Review and publish")]
    [InlineData(ClientProtocol.OpenAiResponses, false, "scan repo", "en", "Review and publish")]
    [InlineData(ClientProtocol.GeminiGenerate, true, "pindai repo", "id", "Tinjau dan terbitkan")]
    public async Task Explicit_scan_never_invokes_orchestration(ClientProtocol protocol, bool stream, string prompt, string language, string success)
    {
        var repo = new RecordingRepoMemory();
        var orchestrator = DispatchProxy.Create<IThreadOrchestrator, RecordingOrchestrator>();
        await using var harness = await CreateHarnessAsync(repo, orchestrator);

        var (status, response, contentType) = await SendAsync(harness, protocol, stream, prompt);

        Assert.Equal(200, status);
        Assert.StartsWith(stream ? "text/event-stream" : "application/json", contentType);
        Assert.Contains(success, response);
        Assert.Equal((harness.ProjectId, language), Assert.Single(repo.Scans));
        Assert.Empty(repo.Offers);
        Assert.Empty(((RecordingOrchestrator)(object)orchestrator).Prompts);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Offer_or_offer_failure_preserves_ordinary_prompt(bool stream, bool offerFails)
    {
        const string prompt = "Please scan repo and show the changes.";
        var repo = new RecordingRepoMemory { OfferFails = offerFails };
        var orchestrator = DispatchProxy.Create<IThreadOrchestrator, RecordingOrchestrator>();
        await using var harness = await CreateHarnessAsync(repo, orchestrator);

        var (status, response, _) = await SendAsync(harness, ClientProtocol.AnthropicMessages, stream, prompt);

        Assert.Equal(200, status);
        Assert.Contains("Normal thread answer", response);
        Assert.Equal(!offerFails, response.Contains("Localized offer", StringComparison.Ordinal));
        Assert.Equal(prompt, Assert.Single(((RecordingOrchestrator)(object)orchestrator).Prompts));
        Assert.Equal((harness.ProjectId, Lang.English), Assert.Single(repo.Offers));
        Assert.Empty(repo.Scans);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scan_refusal_is_returned_without_running_the_prompt(bool stream)
    {
        var repo = new RecordingRepoMemory { ScanFails = true };
        var orchestrator = DispatchProxy.Create<IThreadOrchestrator, RecordingOrchestrator>();
        await using var harness = await CreateHarnessAsync(repo, orchestrator);

        var (status, response, _) = await SendAsync(harness, ClientProtocol.AnthropicMessages, stream, "scan repo");

        Assert.Equal(200, status);
        Assert.Contains("This project cannot be scanned", response);
        Assert.Empty(((RecordingOrchestrator)(object)orchestrator).Prompts);
    }

    [Theory]
    [InlineData("<title-request>scan repo</title-request>", true, false, true)]
    [InlineData("scan repo", false, false, true)]
    [InlineData("scan repo", true, true, true)]
    [InlineData("Show the changes", true, false, false)]
    public async Task Passthrough_requests_do_not_claim_offers_or_consent(string prompt, bool tools, bool toolResult, bool hasProject)
    {
        var repo = new RecordingRepoMemory();
        var orchestrator = DispatchProxy.Create<IThreadOrchestrator, RecordingOrchestrator>();
        await using var harness = await CreateHarnessAsync(repo, orchestrator);

        // No passthrough model is configured in the harness.
        var (status, _, _) = await SendAsync(harness, ClientProtocol.AnthropicMessages, false, prompt, tools, toolResult, hasProject);

        Assert.Equal(503, status);
        Assert.Empty(repo.Scans);
        Assert.Empty(repo.Offers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Explicit_scan_without_local_project_explains_how_to_retry(bool stream)
    {
        var repo = new RecordingRepoMemory();
        var orchestrator = DispatchProxy.Create<IThreadOrchestrator, RecordingOrchestrator>();
        await using var harness = await CreateHarnessAsync(repo, orchestrator);

        var (status, response, _) = await SendAsync(harness, ClientProtocol.AnthropicMessages, stream, "scan repo", hasProject: false);

        Assert.Equal(200, status);
        Assert.Contains("Clone or sync the repository", response);
        Assert.Contains("requires a VPN", response);
        Assert.Empty(repo.Scans);
        Assert.Empty(((RecordingOrchestrator)(object)orchestrator).Prompts);
    }

    private static Task<OrchestrationHarness> CreateHarnessAsync(RecordingRepoMemory repo, IThreadOrchestrator orchestrator) =>
        OrchestrationHarness.CreateAsync(configureServices: services =>
        {
            services.AddSingleton<IRepoMemoryService>(repo);
            services.AddSingleton(orchestrator);
        });

    private static async Task<(int Status, string Response, string ContentType)> SendAsync(OrchestrationHarness harness, ClientProtocol protocol, bool stream,
        string prompt, bool tools = true, bool toolResult = false, bool hasProject = true)
    {
        var text = System.Text.Json.JsonSerializer.Serialize(prompt);
        var message = $$"""{"role":"user","content":{{text}}}""";
        var payload = protocol switch
        {
            ClientProtocol.OpenAiResponses => $$"""{"input":{{text}},"tools":[{"type":"function","name":"test"}]}""",
            ClientProtocol.GeminiGenerate => $$"""{"contents":[{"role":"user","parts":[{"text":{{text}}}]}],"tools":[{"functionDeclarations":[{"name":"test"}]}]}""",
            _ => $$"""{"messages":[{{message}}],"tools":[{"name":"test"}]}"""
        };
        var body = JsonNode.Parse(payload)!.AsObject();
        if (!tools) body.Remove("tools");
        if (toolResult) body["messages"]![0]!["content"] = new JsonArray(
            new JsonObject { ["type"] = "text", ["text"] = prompt }, new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = "call-1" });
        body["model"] = "test-model";
        body["stream"] = stream;
        var http = new DefaultHttpContext { RequestServices = harness.Services };
        http.Request.Method = "POST";
        if (hasProject) http.Request.Headers[ClaudeRequestInspector.ProjectHeader] = harness.Project.Root;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(body.ToJsonString()));
        using var output = new MemoryStream();
        http.Request.Body = input;
        http.Response.Body = output;
        var handler = ActivatorUtilities.CreateInstance<AgentProxyHandler>(harness.Services);
        var call = protocol == ClientProtocol.GeminiGenerate ? new ProxyCall(protocol, "test-model", stream) : new ProxyCall(protocol);
        await handler.HandleAsync(http, call, CancellationToken.None);
        return (http.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()), http.Response.ContentType ?? string.Empty);
    }

    public class RecordingOrchestrator : DispatchProxy
    {
        public List<string> Prompts { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name == nameof(IThreadOrchestrator.RunAsync)
            ? RunAsync((ThreadRequest)args![0]!, (IThreadObserver)args[1]!, (CancellationToken)args[2]!)
            : throw new NotSupportedException(method?.Name);

        private async Task<ThreadResult> RunAsync(ThreadRequest request, IThreadObserver observer, CancellationToken cancellationToken)
        {
            Prompts.Add(request.Prompt);
            const string answer = "Normal thread answer";
            await observer.OnFinalDeltaAsync(answer, cancellationToken);
            return new ThreadResult(Guid.NewGuid(), ThreadStatus.Completed, answer, 0);
        }
    }

    private sealed class RecordingRepoMemory : IRepoMemoryService
    {
        public List<(Guid ProjectId, string Language)> Scans { get; } = [];
        public List<(Guid ProjectId, string Language)> Offers { get; } = [];
        public bool OfferFails { get; init; }
        public bool ScanFails { get; init; }

        public Task<RepoMemoryStatusDto> ScanAsync(Guid projectId, CancellationToken cancellationToken)
        {
            Scans.Add((projectId, Lang.Current));
            if (ScanFails) throw new AppValidationException(Lang.T("Project ini tidak dapat dipindai", "This project cannot be scanned"));
            return Task.FromResult(new RepoMemoryStatusDto(ProjectId: projectId, ProjectName: "Demo", CurrentCommit: "abc",
                ScannedCommit: "abc", IsStale: false, IsScanning: false, ScannedAt: DateTime.UtcNow));
        }

        public Task<string?> GetCliNoticeAsync(Guid projectId, CancellationToken cancellationToken)
        {
            Offers.Add((projectId, Lang.Current));
            return OfferFails ? Task.FromException<string?>(new IOException("Offer unavailable")) : Task.FromResult<string?>("Localized offer");
        }

        public Task<RepoMemoryStatusDto> DeepScanAsync(Guid projectId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<RepoMemoryStatusDto>> StatusesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<RepoMemoryStatusDto>> InboxStatusesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<TeamKnowledgeDto> TeamKnowledgeAsync(Guid projectId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<RepoDraftDto?> DraftAsync(Guid projectId, CancellationToken ct) => throw new NotSupportedException();
        public Task<RepoDraftDto> ReviewAsync(Guid projectId, RepoDraftReviewRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<RepoMemoryStatusDto> PublishAsync(Guid projectId, RepoDraftPublishRequest request, CancellationToken ct) => throw new NotSupportedException();
    }
}
