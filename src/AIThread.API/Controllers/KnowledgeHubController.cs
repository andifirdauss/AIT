using System.Net;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/hub/{projectId:guid}")]
[RequestSizeLimit(64 * 1024)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class KnowledgeHubController(IKnowledgeHub hub) : ControllerBase, IAsyncActionFilter
{
    // Tujuan: membatasi Hub ke klien lokal dan mewajibkan header khusus untuk operasi desktop atau UI.
    // Edge case: alamat non-loopback, origin asing, atau header izin yang hilang dihentikan dengan 403.
    async Task IAsyncActionFilter.OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var address = HttpContext.Connection.RemoteIpAddress;
        var host = Request.Host.Host;
        var desktop = context.ActionDescriptor.RouteValues["action"] is nameof(Tool) or nameof(Identity);
        var origin = Request.Headers.Origin;
        // Only local clients. Require an explicit non-simple header on writes and reject cross-origin requests,
        // including rebinding to an arbitrary hostname. MCP never has a tool to toggle permissions or approve.
        if (address is null || !IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
            || !Uri.TryCreate($"{Request.Scheme}://{host}", UriKind.Absolute, out var local) || !local.IsLoopback
            || origin.Count != 0 && !string.Equals(origin, $"{Request.Scheme}://{Request.Host}", StringComparison.OrdinalIgnoreCase)
            || desktop && (origin.Count > 0 || Request.Headers["X-AIT-Desktop"] != "1")
            || !desktop && (Request.Headers.ContainsKey("X-AIT-Desktop") || Request.Method != "GET" && Request.Headers["X-AIT-Hub-UI"] != "1"))
        {
            context.Result = StatusCode(403);
            return;
        }
        await next();
    }

    [HttpGet("~/api/hub/clients")]
    public ApiResponse<HubClientStatusDto[]> Clients() => ApiResponse<HubClientStatusDto[]>.Ok(hub.GetClients());

    [HttpPut("~/api/hub/clients/{client}")]
    public async Task<ApiResponse<HubClientStatusDto[]>> SetClient(string client, HubClientToggleRequest request, CancellationToken ct) =>
        ApiResponse<HubClientStatusDto[]>.Ok(await hub.SetClientAsync(client, request, HttpContext.Connection.LocalPort, ct));

    [HttpGet("~/api/hub/inbox")]
    public async Task<ApiResponse<HubInboxDto>> Inbox(CancellationToken ct) =>
        ApiResponse<HubInboxDto>.Ok(await hub.InboxAsync(ct));

    [HttpGet]
    public async Task<ApiResponse<HubProjectDto>> Get(Guid projectId, CancellationToken ct) =>
        ApiResponse<HubProjectDto>.Ok(await hub.GetAsync(projectId, ct));

    [HttpGet("~/api/hub/settings")]
    public async Task<ApiResponse<HubSettingsDto>> Settings(CancellationToken ct) =>
        ApiResponse<HubSettingsDto>.Ok(await hub.GetSettingsAsync(ct));

    [HttpPut("~/api/hub/settings")]
    public async Task<ApiResponse<HubSettingsDto>> Configure([FromBody] HubSettingsRequest request, CancellationToken ct) =>
        ApiResponse<HubSettingsDto>.Ok(await hub.ConfigureAsync(request, HttpContext.Connection.LocalPort, ct));

    [HttpPost("preview")]
    public async Task<ApiResponse<HubPreviewDto>> Preview(Guid projectId, [FromBody] HubEnableRequest options, CancellationToken ct) =>
        ApiResponse<HubPreviewDto>.Ok(await hub.PreviewAsync(projectId, options, ct));

    [HttpPost("test")]
    public async Task<ApiResponse<HubConnectionTestDto>> Test(Guid projectId, [FromBody] HubEnableRequest options, CancellationToken ct) =>
        ApiResponse<HubConnectionTestDto>.Ok(await hub.TestAsync(projectId, options, ct));

    [HttpPost("prepare")]
    public async Task<ApiResponse<HubProjectDto>> Prepare(Guid projectId, CancellationToken ct) =>
        ApiResponse<HubProjectDto>.Ok(await hub.PrepareAsync(projectId, ct));

    [HttpGet("summary")]
    public async Task<ApiResponse<HubProjectSummaryDto>> Summary(Guid projectId, CancellationToken ct) =>
        ApiResponse<HubProjectSummaryDto>.Ok(await hub.SummaryAsync(projectId, ct));

    [HttpGet("timeline")]
    public async Task<ApiResponse<HubTimelineDto>> Timeline(Guid projectId, [FromQuery] int take = 100, CancellationToken ct = default) =>
        ApiResponse<HubTimelineDto>.Ok(await hub.TimelineAsync(projectId, take, ct));

    [HttpGet("diagnostics")]
    public async Task<ApiResponse<HubDiagnosticsDto>> Diagnostics(Guid projectId, [FromQuery] string? client, CancellationToken ct) =>
        ApiResponse<HubDiagnosticsDto>.Ok(await hub.DiagnosticsAsync(projectId, client, ct));

    [HttpGet("context")]
    public async Task<ApiResponse<string>> Context(Guid projectId, [FromQuery] string? query, CancellationToken ct) =>
        ApiResponse<string>.Ok(await hub.ContextAsync(projectId, query, ct));

    [HttpPost("reports")]
    public async Task<ApiResponse<HubReportDto>> Propose(Guid projectId, [FromBody] HubReportRequest report, CancellationToken ct) =>
        ApiResponse<HubReportDto>.Ok(await hub.ProposeAsync(projectId, report, ct));

    [HttpPost("reports/{reportId:guid}/approve")]
    public async Task<ApiResponse<HubProjectDto>> Approve(Guid projectId, Guid reportId, CancellationToken ct) =>
        ApiResponse<HubProjectDto>.Ok(await hub.ReviewAsync(projectId, reportId, true, ct));

    [HttpPost("reports/{reportId:guid}/reject")]
    public async Task<ApiResponse<HubProjectDto>> Reject(Guid projectId, Guid reportId, CancellationToken ct) =>
        ApiResponse<HubProjectDto>.Ok(await hub.ReviewAsync(projectId, reportId, false, ct));

    [HttpGet("identity")]
    public async Task<ApiResponse<HubIdentityDto>> Identity(Guid projectId, [FromQuery] string source, CancellationToken ct) =>
        ApiResponse<HubIdentityDto>.Ok(await hub.IdentityAsync(projectId, source, ct));

    [HttpPost("tool/{name}")]
    public async Task<ApiResponse<string>> Tool(Guid projectId, string name, [FromQuery] string source, [FromBody] JsonElement arguments, CancellationToken ct) =>
        ApiResponse<string>.Ok(await hub.ToolAsync(projectId, source, name, arguments, ct));
}
