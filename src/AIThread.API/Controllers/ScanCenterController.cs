using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/scan-center")]
public sealed class ScanCenterController(IScanQueue queue) : ControllerBase
{
    [HttpGet]
    public ApiResponse<IReadOnlyList<ScanJobDto>> List([FromQuery] string? language)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<IReadOnlyList<ScanJobDto>>.Ok(queue.List());
    }

    [HttpPost("enqueue")]
    public async Task<ApiResponse<IReadOnlyList<ScanJobDto>>> EnqueueBatch(ScanBatchRequest request,
        [FromQuery] string? language, CancellationToken cancellationToken)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<IReadOnlyList<ScanJobDto>>.Ok(await queue.EnqueueAsync(request.ProjectIds, request.Mode, cancellationToken));
    }

    [HttpPost("{projectId:guid}/{mode}")]
    public async Task<ApiResponse<ScanJobDto>> Enqueue(Guid projectId, string mode, [FromQuery] string? language,
        CancellationToken cancellationToken)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<ScanJobDto>.Ok(await queue.EnqueueAsync(projectId, mode, cancellationToken));
    }

    [HttpPost("{jobId:guid}/stop")]
    public ApiResponse<ScanJobDto> Stop(Guid jobId, [FromQuery] string? language)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<ScanJobDto>.Ok(queue.Stop(jobId));
    }
}
