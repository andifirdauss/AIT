using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/repo-memory")]
public sealed class RepoMemoryController(IRepoMemoryService scans) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<RepoMemoryStatusDto>>> Statuses([FromQuery] string? language, CancellationToken cancellationToken)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<IReadOnlyList<RepoMemoryStatusDto>>.Ok(await scans.StatusesAsync(cancellationToken));
    }

    [HttpPost("{projectId:guid}/scan")]
    public async Task<ApiResponse<RepoMemoryStatusDto>> Scan(Guid projectId, [FromQuery] string? language, CancellationToken cancellationToken)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<RepoMemoryStatusDto>.Ok(await scans.ScanAsync(projectId, cancellationToken));
    }

    [HttpPost("{projectId:guid}/deep-scan")]
    public async Task<ApiResponse<RepoMemoryStatusDto>> DeepScan(Guid projectId, [FromQuery] string? language, CancellationToken cancellationToken)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<RepoMemoryStatusDto>.Ok(await scans.DeepScanAsync(projectId, cancellationToken));
    }

    [HttpGet("{projectId:guid}/team")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<ApiResponse<TeamKnowledgeDto>>> Team(Guid projectId, CancellationToken cancellationToken)
    {
        var ip = HttpContext.Connection.RemoteIpAddress;
        var origin = $"{Request.Scheme}://{Request.Host}";
        if (ip == null || !System.Net.IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)
            || !Uri.TryCreate(origin, UriKind.Absolute, out var uri) || !uri.IsLoopback
            || Request.Headers.Origin.Count != 0 && !string.Equals(Request.Headers.Origin, origin, StringComparison.OrdinalIgnoreCase))
            return StatusCode(403, ApiResponse<object>.Fail(Lang.T("Buka dari komputer ini.", "Open on this computer.")));
        return ApiResponse<TeamKnowledgeDto>.Ok(await scans.TeamKnowledgeAsync(projectId, cancellationToken));
    }

    [HttpGet("{projectId:guid}/draft")]
    public async Task<ApiResponse<RepoDraftDto?>> Draft(Guid projectId, CancellationToken cancellationToken) =>
        ApiResponse<RepoDraftDto?>.Ok(await scans.DraftAsync(projectId, cancellationToken));

    [HttpPost("{projectId:guid}/draft/review")]
    public async Task<ApiResponse<RepoDraftDto>> Review(Guid projectId, RepoDraftReviewRequest request,
        [FromQuery] string? language, CancellationToken cancellationToken)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<RepoDraftDto>.Ok(await scans.ReviewAsync(projectId, request, cancellationToken));
    }

    [HttpPost("{projectId:guid}/draft/publish")]
    public async Task<ApiResponse<RepoMemoryStatusDto>> Publish(Guid projectId, RepoDraftPublishRequest request,
        [FromQuery] string? language, CancellationToken cancellationToken)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<RepoMemoryStatusDto>.Ok(await scans.PublishAsync(projectId, request, cancellationToken));
    }

    [HttpPost("{projectId:guid}/offer")]
    public async Task<ApiResponse<string?>> Offer(Guid projectId, [FromQuery] string? language, CancellationToken cancellationToken)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<string?>.Ok(await scans.GetCliNoticeAsync(projectId, cancellationToken));
    }
}
