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

    [HttpPost("{projectId:guid}/findings/{findingId:guid}/review")]
    public async Task<ApiResponse<RepoMemoryFindingDto>> ReviewFinding(Guid projectId, Guid findingId,
        [FromBody] RepoMemoryFindingReviewRequest request, [FromQuery] string? language, CancellationToken cancellationToken)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<RepoMemoryFindingDto>.Ok(await scans.ReviewFindingAsync(projectId, findingId, request, cancellationToken));
    }

    [HttpPost("{projectId:guid}/offer")]
    public async Task<ApiResponse<string?>> Offer(Guid projectId, [FromQuery] string? language, CancellationToken cancellationToken)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<string?>.Ok(await scans.GetCliNoticeAsync(projectId, cancellationToken));
    }
}
