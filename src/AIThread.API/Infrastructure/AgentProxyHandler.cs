using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;
using AIThread.Common.Chat;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.CliBackend;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Proxy;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace AIThread.API.Infrastructure;

// What a controller knows about the call it received. Gemini carries model and streaming in the URL.
public sealed record ProxyCall(ClientProtocol Protocol, string? Model = null, bool? Stream = null, string? GeminiAction = null);

// The proxy behind every client protocol (Anthropic Messages, OpenAI chat/responses, Gemini). Main agent turns from
// sessions inside a project (a folder with .git or a build manifest) are orchestrated (planner -> executors -> wrapper) and answered in the client's
// own format; everything else is forwarded untouched to the same endpoint of 9router, which translates it for
// whichever provider the passthrough model lives on.
public sealed class AgentProxyHandler(
    ISettingService settingService,
    INineRouterService router,
    INodeService nodeService,
    IProjectService projectService,
    IThreadOrchestrator orchestrator,
    IActivityLogService activityLog,
    IContextKeeper contextKeeper,
    ISecretGuard secrets,
    ILogger<AgentProxyHandler> logger,
    IRepoMemoryService repoMemory,
    IPendingQuestionStore questions,
    IPendingApprovalStore publishApprovals,
    IThreadRegistry registry)
{
    private static readonly string[] AnthropicForwardedHeaders = ["anthropic-version", "anthropic-beta"];
    private static readonly string[] InspectedHeaders =
        [ClaudeRequestInspector.ProjectHeader, ClaudeRequestInspector.LegacySolutionHeader, ClaudeRequestInspector.WorkingDirectoryHeader, .. ClaudeRequestInspector.SessionHeaders];

    // Tujuan: menerima permintaan dari protokol klien, memilih orkestrasi AIT atau passthrough, lalu menulis respons sesuai protokol.
    // Proses: baca dan validasi JSON, inspeksi sesi/proyek, jalankan thread bila memenuhi syarat; selain itu teruskan ke model.
    // Edge case: sesi di luar proyek, body tidak valid, atau otorisasi gagal menghasilkan respons error tanpa menjalankan orkestrasi.
    public async Task HandleAsync(HttpContext http, ProxyCall call, CancellationToken cancellationToken)
    {
        var raw = await ReadBodyAsync(http.Request, cancellationToken);
        var settings = await settingService.GetRuntimeAsync(cancellationToken);
        if (!IsAuthorized(http.Request, settings))
        {
            await WriteErrorAsync(http.Response, call.Protocol, StatusCodes.Status401Unauthorized, "authentication_error", "Invalid AIT proxy key (ANTHROPIC_AUTH_TOKEN / OPENAI_API_KEY / GEMINI_API_KEY).");
            return;
        }

        if (!TryParse(raw, out var body))
        {
            await WriteErrorAsync(http.Response, call.Protocol, StatusCodes.Status400BadRequest, "invalid_request_error", "Request body must be a JSON object.");
            return;
        }

        // Always strip adapter-only data, even for a request that turns out to be passthrough.
        string? marker = http.Request.Headers["X-AIThread-Progress"].ToString();
        if (body["metadata"] is JsonObject metadata && metadata.Remove("aithread_progress", out var rawMarker)
            && rawMarker is JsonValue value && value.TryGetValue<string>(out var metadataId)) marker = metadataId;
        if (Guid.TryParseExact(marker, "D", out var requestId) && requestId != Guid.Empty && LocalOnlyAttribute.Allowed(http))
            http.Items[typeof(ILiveProgressObserver)] = requestId;

        var canonical = ProtocolAdapter.ToCanonical(call.Protocol, body, call.Model, call.Stream);
        var info = ClaudeRequestInspector.Inspect(canonical, InspectedHeaderValues(http.Request, call.Protocol), raw.Length);
        NativeChoiceClient? choiceClient = null;
        string? choiceTool = null;
        var approvals = false;
        if (call.Protocol == ClientProtocol.AnthropicMessages)
        {
            choiceClient = NativeCliChoices.Client(http.Request, body, info.SessionId);
            approvals = NativeCliChoices.SupportsApproval(http.Request, body, choiceClient) && LocalOnlyAttribute.Allowed(http);
            (body["metadata"] as JsonObject)?.Remove("aithread_choice");
            if (NativeCliChoices.ReadResult(body) is { } reply)
            {
                await ResumeChoiceAsync(http, call, info, body, settings.OrchestrationEnabled ? choiceClient : null, reply, approvals, cancellationToken);
                return;
            }
            choiceTool = NativeCliChoices.OfferedTool(body, choiceClient);
        }

        var reason = settings.OrchestrationEnabled ? info.Reason : "orchestration disabled";

        if (settings.OrchestrationEnabled && info.IsOrchestratable)
        {
            var userTurn = IsCurrentUserTurn(canonical);
            var project = await ResolveSessionProjectAsync(info, cancellationToken);
            if (userTurn && info.Images.Count == 0 && RepoScanReply.Language(info.Prompt) is { } scanLanguage)
            {
                using var scanScope = Lang.Use(scanLanguage);
                await ScanRepoAsync(http, call, info, project?.ProjectId, cancellationToken);
                return;
            }

            if (project is not null)
            {
                await OrchestrateAsync(http, call, info, project, canonical, userTurn, choiceClient, choiceTool, approvals, cancellationToken);
                return;
            }
            reason = "session outside any project (no project marker)";
        }

        await PassthroughAsync(http, call, body, info, reason, settings, cancellationToken);
    }

    // Tujuan: memeriksa kunci proxy AIT memakai konfigurasi runtime terbaru.
    // Edge case: kunci tidak sah dikembalikan sebagai false dan controller dapat mengirim error autentikasi.
    public async Task<bool> AuthorizeAsync(HttpRequest request, CancellationToken cancellationToken) =>
        IsAuthorized(request, await settingService.GetRuntimeAsync(cancellationToken));

    // Null when the session is outside any project, or when the check itself fails (the prompt then still
    // reaches a model instead of breaking the user's session).
    private async Task<ProjectContext?> ResolveSessionProjectAsync(ClaudeRequestInfo info, CancellationToken cancellationToken)
    {
        try
        {
            return await projectService.ResolveSessionAsync(info.SessionId, info.WorkingDirectory, info.ProjectHint, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not resolve the project of session {SessionId}.", info.SessionId);
            activityLog.Error("proxy", Lang.T($"Project sesi tidak dapat ditentukan ({ex.Message}); prompt diteruskan tanpa orkestrasi.", $"The session's project cannot be determined ({ex.Message}); the prompt is forwarded without orchestration."));
            return null;
        }
    }

    private async Task OrchestrateAsync(HttpContext http, ProxyCall call, ClaudeRequestInfo info, ProjectContext project, JsonObject canonical,
        bool userTurn, NativeChoiceClient? choiceClient, string? choiceTool, bool approvals, CancellationToken cancellationToken)
    {
        // With a context pack, only the turns after the thread that wrote it still need to travel as conversation.
        var session = await ResolveSessionAsync(info, project, cancellationToken);
        var conversation = session?.PackMessageIndex is { } packIndex
            ? ClaudeRequestInspector.HistoryAfter(canonical, packIndex)
            : info.ConversationContext;

        // Also for the errors below: the CLI gets them in the language of its prompt.
        using var language = Lang.Use(TextLanguage.LangOfPrompt(info.Prompt, conversation));
        var notice = userTurn ? await RepoNoticeAsync(project.ProjectId, cancellationToken) : null;

        var request = new ThreadRequest(
            ThreadSource.ClaudeCode,
            info.Prompt,
            info.PromptContext,
            conversation,
            info.WorkingDirectory,
            project.ProjectId,
            info.SessionId,
            session?.Context,
            info.Images,
            ProxyUrlResolver.Resolve(http)) { NativeChoiceClient = userTurn && choiceTool is not null ? choiceClient : null, NativeApprovals = approvals };
        await WriteThreadAsync(http, call, info, notice, userTurn ? choiceTool : null,
            async (observer, ct) => await orchestrator.RunAsync(request, observer, ct), null, cancellationToken);
    }

    private async Task ResumeChoiceAsync(HttpContext http, ProxyCall call, ClaudeRequestInfo info, JsonObject body,
        NativeChoiceClient? client, NativeCliChoices.Result reply, bool approvals, CancellationToken cancellationToken)
    {
        // Resolve the project independently of the wire tool id. Never treat tool output as a user prompt.
        var session = info.SessionId;
        var project = client is not null && client == reply.Client && session is not null
            ? await ResolveSessionProjectAsync(info, cancellationToken) : null;
        var pending = project is not null && client is { } source
            ? questions.FindNative(session!, project.ProjectId, source, reply.Id) : null;
        var publish = pending is null && project is not null && client is { } host
            ? publishApprovals.FindNative(session!, project.ProjectId, host, reply.Id) : null;
        var picker = pending?.NativeChoice ?? publish?.NativeChoice;
        using var language = Lang.Use(picker?.Language ?? TextLanguage.LangOfPrompt(info.Prompt));
        string Rejected()
        {
            var message = Lang.T("Pilihan tidak diterapkan. Jika AIT masih menunggu, balas dengan nomor pilihan atau jawaban Anda.",
                "The choice was not applied. If AIT is still waiting, reply with the option number or your own answer.");
            var card = pending is not null ? questions.FindNative(session!, pending.ProjectId, client!.Value, reply.Id)?.Question.ToText()
                : publish is not null ? publishApprovals.FindNative(session!, publish.ProjectId, client!.Value, reply.Id)?.Request.ToText() : null;
            return card is null ? message : message + "\n\n" + secrets.Redact(card);
        }

        var choiceTool = NativeCliChoices.OfferedTool(body, client);
        Task<ThreadResult?> Run(IThreadObserver observer, CancellationToken ct)
        {
            if (picker is null || reply.Answer is not { } answer) return Task.FromResult<ThreadResult?>(null);
            // The exact command, options and order that the developer saw must match the pending prompt.
            if (picker.IsApproval && (!approvals || choiceTool is null || !JsonNode.DeepEquals(reply.Input, NativeCliChoices.Tool(picker, choiceTool).Input)))
                return Task.FromResult<ThreadResult?>(null);
            var request = new ThreadRequest(ThreadSource.ClaudeCode, string.Empty, null, null, info.WorkingDirectory,
                project!.ProjectId, session, DashboardUrl: ProxyUrlResolver.Resolve(http))
                { NativeChoiceClient = choiceTool is not null ? client : null, NativeApprovals = approvals };
            return orchestrator.RunNativeAnswerAsync(request, client!.Value, reply.Id, answer, observer, ct);
        }

        await WriteThreadAsync(http, call, info, null, choiceTool, Run, Rejected, cancellationToken);
    }

    private async Task WriteThreadAsync(HttpContext http, ProxyCall call, ClaudeRequestInfo info, string? notice, string? toolName,
        Func<IThreadObserver, CancellationToken, Task<ThreadResult?>> run, Func<string>? rejected, CancellationToken cancellationToken)
    {
        IThreadObserver Observe(IThreadObserver inner) => http.Items[typeof(ILiveProgressObserver)] is Guid requestId
            ? new LiveObserver(inner, registry, requestId) : inner;

        if (!info.Stream)
        {
            try
            {
                var result = await run(Observe(NullThreadObserver.Instance), cancellationToken);
                var text = result?.FinalText ?? rejected!();
                if (notice is not null) text = notice + "\n\n" + text;
                var message = toolName is not null && result?.NativeChoice is { } choice
                    ? ClientResponses.AnthropicMessage(info.Model, text, info.EstimatedInputTokens, NativeCliChoices.Tool(choice, toolName))
                    : ClientResponses.Message(call.Protocol, info.Model, text, info.EstimatedInputTokens);
                http.Response.ContentType = "application/json";
                await http.Response.WriteAsync(JsonSerializer.Serialize(message), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Orchestration failed before the thread started.");
                await WriteErrorAsync(http.Response, call.Protocol, StatusCodes.Status500InternalServerError, "api_error", $"AIT: {ex.Message}");
            }
            return;
        }

        await using var writer = ClientResponses.CreateWriter(call.Protocol, http.Response, info.Model);
        await writer.StartAsync(info.EstimatedInputTokens, cancellationToken);
        try
        {
            if (notice is not null) await writer.TextAsync(notice + "\n\n", cancellationToken);
            var result = await run(Observe(new SseThreadObserver(writer)), cancellationToken);
            if (result is null) await writer.TextAsync(rejected!(), cancellationToken);
            else if (toolName is not null && writer is AnthropicSseWriter anthropic && result.NativeChoice is { } choice)
                anthropic.SetToolUse(NativeCliChoices.Tool(choice, toolName));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Failures inside a thread are reported by the orchestrator; this covers setup errors (e.g. database down).
            logger.LogError(ex, "Orchestration failed before the thread started.");
            await writer.TextAsync(Lang.T($"❌ AIT gagal memulai thread: {ex.Message}", $"❌ AIT failed to start the thread: {ex.Message}"), cancellationToken);
        }

        if (!cancellationToken.IsCancellationRequested) await writer.FinishAsync(cancellationToken);
    }

    // An assistant prefill after the last user message must not claim an offer or grant consent.
    private static bool IsCurrentUserTurn(JsonObject canonical)
    {
        if (canonical["messages"] is not JsonArray messages) return false;
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var role = messages[i]?["role"]?.ToString();
            if (!string.Equals(role, "system", StringComparison.OrdinalIgnoreCase))
                return string.Equals(role, "user", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private async Task<string?> RepoNoticeAsync(Guid projectId, CancellationToken cancellationToken)
    {
        try
        {
            return await repoMemory.GetCliNoticeAsync(projectId, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not retrieve the repository memory offer for project {ProjectId}.", projectId);
            return null;
        }
    }

    private async Task ScanRepoAsync(HttpContext http, ProxyCall call, ClaudeRequestInfo info, Guid? projectId, CancellationToken cancellationToken)
    {
        if (!info.Stream)
        {
            var text = await ScanRepoTextAsync(projectId, cancellationToken);
            http.Response.ContentType = "application/json";
            await http.Response.WriteAsync(JsonSerializer.Serialize(ClientResponses.Message(call.Protocol, info.Model, text, info.EstimatedInputTokens)), cancellationToken);
            return;
        }

        await using var writer = ClientResponses.CreateWriter(call.Protocol, http.Response, info.Model);
        await writer.StartAsync(info.EstimatedInputTokens, cancellationToken);
        await writer.TextAsync(await ScanRepoTextAsync(projectId, cancellationToken), cancellationToken);
        if (!cancellationToken.IsCancellationRequested) await writer.FinishAsync(cancellationToken);
    }

    private async Task<string> ScanRepoTextAsync(Guid? projectId, CancellationToken cancellationToken)
    {
        if (projectId is not { } id) return RepoScanReply.MissingProject;
        try
        {
            var status = await repoMemory.ScanAsync(id, cancellationToken);
            return RepoScanReply.Success(status);
        }
        catch (AppValidationException ex)
        {
            return $"{RepoScanReply.Failure} {ex.Message}";
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Repository memory scan failed for project {ProjectId}.", projectId);
            return RepoScanReply.Failure;
        }
    }

    // A failed lookup only costs continuity: the planner then gets the recent conversation as before.
    private async Task<ResolvedSession?> ResolveSessionAsync(ClaudeRequestInfo info, ProjectContext project, CancellationToken cancellationToken)
    {
        try
        {
            return await contextKeeper.ResolveAsync(project.ProjectId, info.Anchors, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not resolve the context pack of session {SessionId}.", info.SessionId);
            return null;
        }
    }

    private sealed class LiveObserver(IThreadObserver inner, IThreadRegistry registry, Guid requestId) : ILiveProgressObserver
    {
        public void Bind(Guid threadId) => registry.BindRequest(requestId, threadId);
        public Task OnProgressAsync(string line, CancellationToken cancellationToken) => inner.OnProgressAsync(line, cancellationToken);
        public Task OnFinalDeltaAsync(string delta, CancellationToken cancellationToken) => inner.OnFinalDeltaAsync(delta, cancellationToken);
    }

    private async Task PassthroughAsync(HttpContext http, ProxyCall call, JsonObject body, ClaudeRequestInfo info, string reason, RuntimeSettings settings, CancellationToken cancellationToken)
    {
        var model = await PassthroughModelAsync(settings, cancellationToken);
        if (model is null)
        {
            await WriteErrorAsync(http.Response, call.Protocol, StatusCodes.Status503ServiceUnavailable, "api_error",
                Lang.T("AIT: passthrough model belum diatur (menu Pengaturan) dan tidak ada node aktif yang bisa dipakai.", "AIT: no passthrough model is set (Setting menu) and there is no active node to use."));
            return;
        }

        // A node model served by an official CLI (CliBackend) has no 9router route to forward the client's own request
        // to: the request is answered as text by that CLI instead.
        if (CliModelId.IsCli(model))
        {
            await CliPassthroughAsync(http, call, body, info, model, reason, cancellationToken);
            return;
        }

        // Gemini names the model in the URL; the other protocols carry it in the body.
        var requestedModel = call.Protocol == ClientProtocol.GeminiGenerate ? call.Model : body["model"]?.ToString();
        if (call.Protocol != ClientProtocol.GeminiGenerate) body["model"] = model;

        var path = ProtocolAdapter.RouterPath(call.Protocol, model, call.GeminiAction, ForwardQuery(http.Request));

        // The client's own file reads travel in this request too. Its edits come back with the placeholders, which the
        // PreToolUse hook of Claude Code (ClaudeHookConfig) turns back into the values before they are written.
        var masked = 0;
        if (secrets.MaskPassthrough)
        {
            using var tally = secrets.BeginTally();
            secrets.RedactJson(body);
            masked = secrets.TallyCount;
        }

        HttpResponseMessage upstream;
        try
        {
            upstream = await router.ForwardAsync(path, body.ToJsonString(), ForwardHeaderValues(http.Request, call.Protocol), cancellationToken);
        }
        catch (NineRouterException ex)
        {
            await WriteErrorAsync(http.Response, call.Protocol, StatusCodes.Status502BadGateway, "api_error", ex.Message);
            return;
        }

        using (upstream)
        {
            http.Response.StatusCode = (int)upstream.StatusCode;
            http.Response.ContentType = upstream.Content.Headers.ContentType?.ToString() ?? "application/json";
            http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            await using var stream = await upstream.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await http.Response.Body.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                await http.Response.Body.FlushAsync(cancellationToken);
            }
        }

        activityLog.Debug("proxy", $"Passthrough ({reason}) [{call.Protocol}] {requestedModel} → {model} [{(int)upstream.StatusCode}]"
                                   + (masked > 0 ? Lang.T($" · 🔒 {masked} secret disamarkan", $" · 🔒 {masked} secret(s) masked") : string.Empty));
    }

    // Passthrough on an official CLI: the client's request becomes plain chat messages (PassthroughTranscript), the CLI
    // answers through router.ChatAsync (masked like every model call), and the text goes back in the client's own
    // format. Text only: the client's tools are not offered (a session outside any project can talk, not act).
    private async Task CliPassthroughAsync(HttpContext http, ProxyCall call, JsonObject body, ClaudeRequestInfo info, string model, string reason,
        CancellationToken cancellationToken)
    {
        var (messages, hadTools) = PassthroughTranscript.ToMessages(call.Protocol, body);
        if (messages.Count == 0)
        {
            await WriteErrorAsync(http.Response, call.Protocol, StatusCodes.Status400BadRequest, "invalid_request_error", "AIT: the request has no message.");
            return;
        }

        var request = new ChatCompletionRequest { Model = model, Messages = messages };
        var shownModel = string.IsNullOrWhiteSpace(info.Model) || info.Model == "unknown" ? model : info.Model;
        var started = DateTime.UtcNow;
        if (!info.Stream)
        {
            try
            {
                var result = await router.ChatAsync(request, null, cancellationToken);
                http.Response.ContentType = "application/json";
                await http.Response.WriteAsync(JsonSerializer.Serialize(ClientResponses.Message(call.Protocol, shownModel, result.Content, result.PromptTokens)), cancellationToken);
            }
            catch (NineRouterException ex)
            {
                await WriteErrorAsync(http.Response, call.Protocol, ex.StatusCode is >= 400 and < 600 ? ex.StatusCode.Value : StatusCodes.Status502BadGateway, "api_error", $"AIT: {ex.Message}");
                LogCliPassthrough(call, info, model, reason, hadTools, started, ex.Message);
                return;
            }
            LogCliPassthrough(call, info, model, reason, hadTools, started, null);
            return;
        }

        await using var writer = ClientResponses.CreateWriter(call.Protocol, http.Response, shownModel);
        await writer.StartAsync(info.EstimatedInputTokens, cancellationToken);
        string? error = null;
        try
        {
            await router.ChatAsync(request, delta => writer.TextAsync(delta, cancellationToken), cancellationToken);
        }
        catch (NineRouterException ex)
        {
            // The stream has started: the failure can only travel as text.
            error = ex.Message;
            await writer.TextAsync($"❌ AIT: {ex.Message}", cancellationToken);
        }
        if (!cancellationToken.IsCancellationRequested) await writer.FinishAsync(cancellationToken);
        LogCliPassthrough(call, info, model, reason, hadTools, started, error);
    }

    private void LogCliPassthrough(ProxyCall call, ClaudeRequestInfo info, string model, string reason, bool hadTools, DateTime started, string? error)
    {
        var seconds = (DateTime.UtcNow - started).TotalSeconds;
        var tools = hadTools ? Lang.T(" · tanpa tool klien", " · without the client's tools") : string.Empty;
        var line = $"Passthrough CLI ({reason}) [{call.Protocol}] {info.Model} → {model} · {seconds:0.0}s{tools}";
        if (error is null) activityLog.Debug("proxy", line);
        else activityLog.Warn("proxy", $"{line} · {error}");
    }

    // Explicit setting first, then the cheapest configured workers.
    public async Task<string?> PassthroughModelAsync(RuntimeSettings settings, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(settings.PassthroughModel)) return settings.PassthroughModel;
        try
        {
            return (await nodeService.GetActiveAsync(NodeRole.Wrapper, cancellationToken)).FirstOrDefault()?.Model
                   ?? (await nodeService.GetActiveAsync(NodeRole.Executor, cancellationToken)).FirstOrDefault()?.Model;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not resolve a passthrough model.");
            return null;
        }
    }

    // The proxy key arrives however the client's SDK sends an API key: Bearer (Anthropic, OpenAI), x-api-key
    // (Anthropic), x-goog-api-key or ?key= (Gemini).
    private static bool IsAuthorized(HttpRequest request, RuntimeSettings settings)
    {
        if (string.IsNullOrEmpty(settings.ProxyApiKey)) return true;

        var authorization = request.Headers.Authorization.ToString();
        var presented = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? authorization[7..].Trim()
            : FirstNonEmpty(request.Headers["x-api-key"].ToString(), request.Headers["x-goog-api-key"].ToString(), request.Query["key"].ToString());

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(settings.ProxyApiKey));
    }

    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? string.Empty;

    private static async Task<string> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private static bool TryParse(string raw, out JsonObject body)
    {
        body = null!;
        try
        {
            if (JsonNode.Parse(raw) is not JsonObject parsed) return false;
            body = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static IReadOnlyDictionary<string, string?> InspectedHeaderValues(HttpRequest request, ClientProtocol protocol)
    {
        var headers = InspectedHeaders.ToDictionary(h => h, h => (string?)request.Headers[h].ToString(), StringComparer.OrdinalIgnoreCase);
        if (protocol == ClientProtocol.AnthropicMessages && request.Headers["X-AIThread-Cwd-Encoding"].ToString() == "uri")
        {
            var name = ClaudeRequestInspector.WorkingDirectoryHeader;
            headers[name] = request.Headers[name].Count == 1 ? NativeCliChoices.DecodePath(headers[name]!) : null;
        }
        return headers;
    }

    public static IReadOnlyDictionary<string, string> ForwardHeaderValues(HttpRequest request, ClientProtocol protocol) =>
        protocol != ClientProtocol.AnthropicMessages
            ? new Dictionary<string, string>()
            : AnthropicForwardedHeaders
                .Where(h => request.Headers.ContainsKey(h))
                .ToDictionary(h => h, h => request.Headers[h].ToString(), StringComparer.OrdinalIgnoreCase);

    // The client's query string minus its credential: `?key=` holds the AIThread proxy key for Gemini clients.
    private static string ForwardQuery(HttpRequest request)
    {
        var pairs = request.Query
            .Where(q => !q.Key.Equals("key", StringComparison.OrdinalIgnoreCase))
            .SelectMany(q => q.Value.Select(v => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(v ?? string.Empty)}"))
            .ToList();
        return pairs.Count == 0 ? string.Empty : "?" + string.Join('&', pairs);
    }

    public static async Task WriteErrorAsync(HttpResponse response, ClientProtocol protocol, int statusCode, string type, string message)
    {
        response.StatusCode = statusCode;
        response.ContentType = "application/json";
        await response.WriteAsync(JsonSerializer.Serialize(ClientResponses.Error(protocol, statusCode, type, message)));
    }
}
