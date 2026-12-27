using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/knowledge-inbox")]
public sealed class KnowledgeInboxController(IRepoMemoryService scans, IKnowledgeReminder reminder) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<KnowledgeInboxDto>> List([FromQuery] string? language, CancellationToken cancellationToken)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return ApiResponse<KnowledgeInboxDto>.Ok(KnowledgeInboxDto.From(await scans.InboxStatusesAsync(cancellationToken)));
    }

    [HttpGet("summary")]
    public async Task<ApiResponse<KnowledgeSummaryDto>> Summary(CancellationToken cancellationToken) =>
        ApiResponse<KnowledgeSummaryDto>.Ok(KnowledgeSummaryDto.From(await scans.InboxStatusesAsync(cancellationToken)));

    [HttpPost("reminder")]
    [Consumes("application/json")]
    public async Task<ApiResponse<KnowledgeSummaryDto?>> Reminder(CancellationToken cancellationToken)
    {
        var summary = KnowledgeSummaryDto.From(await scans.InboxStatusesAsync(cancellationToken));
        return ApiResponse<KnowledgeSummaryDto?>.Ok(summary.PendingCount > 0 && await reminder.TryClaimAsync(cancellationToken)
            ? summary : null);
    }
}
