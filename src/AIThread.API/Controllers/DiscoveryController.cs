using System.Net;
using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/discovery")]
[RequestSizeLimit(8192)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DiscoveryController(IRepositoryDiscovery discovery, IProjectService projects) : ControllerBase, IAsyncActionFilter
{
    async Task IAsyncActionFilter.OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var ip = HttpContext.Connection.RemoteIpAddress;
        var origin = $"{Request.Scheme}://{Request.Host}";
        if (ip is null || !IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)
            || !Uri.TryCreate(origin, UriKind.Absolute, out var local) || !local.IsLoopback
            || Request.Headers.Origin.Count != 0 && !string.Equals(Request.Headers.Origin, origin, StringComparison.OrdinalIgnoreCase)
            || Request.Method != "GET" && Request.Headers["X-AIT-Discovery"] != "1")
        {
            context.Result = StatusCode(403);
            return;
        }
        await next();
    }

    [HttpGet]
    public async Task<ApiResponse<Guid[]>> Pending(CancellationToken ct) => ApiResponse<Guid[]>.Ok(await discovery.PendingAsync(ct));

    [HttpGet("{id:guid}")]
    public async Task<ApiResponse<DiscoveryReport>> View(Guid id, CancellationToken ct) =>
        ApiResponse<DiscoveryReport>.Ok(await discovery.ReportAsync(id, ct));

    [HttpPost("{id:guid}/settings")]
    public async Task<ApiResponse<DiscoveryReport>> Settings(Guid id, DiscoveryConsent request, CancellationToken ct) =>
        ApiResponse<DiscoveryReport>.Ok(await discovery.ConfigureAsync(id, request, ct));

    [HttpPost("{id:guid}/analyze")]
    public async Task<ApiResponse<DiscoveryReport>> Analyze(Guid id, DiscoveryAnalysisRequest request, CancellationToken ct) =>
        ApiResponse<DiscoveryReport>.Ok(await discovery.AnalyzeAsync(id, request, ct));

    [HttpPost("{id:guid}/confirm")]
    [RequestSizeLimit(262144)]
    public async Task<ApiResponse<DiscoveryReport>> Confirm(Guid id, DiscoveryReview request, CancellationToken ct) =>
        ApiResponse<DiscoveryReport>.Ok(await discovery.ConfirmAsync(id, request, projects, ct));

    [HttpGet("{id:guid}/evidence")]
    public async Task<ApiResponse<DiscoveryExcerpt>> Evidence(Guid id, Guid sourceId, string name, string fingerprint, int index, CancellationToken ct) =>
        ApiResponse<DiscoveryExcerpt>.Ok(await discovery.EvidenceAsync(id, sourceId, name, fingerprint, index, ct));

    [HttpPost("{id:guid}")]
    public async Task<ApiResponse<DiscoveryReport>> Change(Guid id, DiscoveryAction action, CancellationToken ct) =>
        ApiResponse<DiscoveryReport>.Ok(await discovery.ChangeAsync(id, action, projects, ct));
}
