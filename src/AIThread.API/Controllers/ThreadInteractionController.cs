using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/threads/{id:guid}/interaction")]
[MyTasksLocal]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ThreadInteractionController(IPendingQuestionStore questions, IPendingApprovalStore publishApprovals,
    IThreadOrchestrator orchestrator) : ControllerBase
{
    [HttpGet]
    public ApiResponse<ThreadInteractionDto?> Get(Guid id)
    {
        // Never serialize the planner conversation, executable commands, database parameters or publish job.
        if (questions.Find(id) is { } pending)
        {
            var question = pending.Question;
            var options = question.Options.Select(o => string.IsNullOrWhiteSpace(o.Description)
                ? o.Label : $"{o.Label} — {o.Description}").ToArray();
            return ApiResponse<ThreadInteractionDto?>.Ok(new(pending.Token, question.Question, options,
                question.Approval?.Request.ToDto(afterThread: false)));
        }

        return ApiResponse<ThreadInteractionDto?>.Ok(publishApprovals.Find(id) is { } publish
            ? new(publish.Token, publish.Request.Reason, [], publish.Request.ToDto(afterThread: true)) : null);
    }

    [HttpPost]
    [RequestSizeLimit(32_768)]
    public async Task<ApiResponse<Guid>> Reply(Guid id, [FromBody] ThreadInteractionReply reply, CancellationToken ct) =>
        ApiResponse<Guid>.Ok(await orchestrator.ReplyInBackgroundAsync(id, reply, ct));
}
