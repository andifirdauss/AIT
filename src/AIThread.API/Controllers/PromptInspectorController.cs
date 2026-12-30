using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/prompt-inspector/{nodeId:guid}")]
public class PromptInspectorController(IPromptInspectorService inspector) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PromptInspectorDto>>> Get(Guid nodeId, [FromQuery] Guid? revision, CancellationToken cancellationToken) =>
        ApiResponse<PromptInspectorDto>.Ok(await inspector.PreviewAsync(nodeId, revision, cancellationToken));

    [HttpPost("revisions")]
    public async Task<ActionResult<ApiResponse<PromptRevisionDto>>> Create(Guid nodeId, SavePromptRevisionRequest request, CancellationToken cancellationToken) =>
        ApiResponse<PromptRevisionDto>.Ok(await inspector.CreateAsync(nodeId, request, cancellationToken));

    [HttpPut("active")]
    public async Task<ActionResult<ApiResponse<Guid?>>> Activate(Guid nodeId, ActivatePromptRevisionRequest request, CancellationToken cancellationToken) =>
        ApiResponse<Guid?>.Ok(await inspector.ActivateAsync(nodeId, request.RevisionId, cancellationToken));

    [HttpDelete("revisions/{revisionId:guid}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid nodeId, Guid revisionId, CancellationToken cancellationToken) =>
        ApiResponse<bool>.Ok(await inspector.DeleteAsync(nodeId, revisionId, cancellationToken));

    [HttpPost("compare")]
    public async Task<ActionResult<ApiResponse<PromptComparisonDto>>> Compare(Guid nodeId, ComparePromptRevisionsRequest request, CancellationToken cancellationToken) =>
        ApiResponse<PromptComparisonDto>.Ok(await inspector.CompareAsync(nodeId, request, cancellationToken));
}

[ApiController]
[PromptTraceLocal]
[Route("api/prompt-trace/{nodeId:guid}")]
public class PromptTraceController(IPromptTrace trace) : ControllerBase
{
    [HttpGet]
    public ActionResult<ApiResponse<PromptTraceDto>> Get(Guid nodeId) => ApiResponse<PromptTraceDto>.Ok(trace.Get(nodeId));

    [HttpPut]
    public ActionResult<ApiResponse<PromptTraceDto>> Set(Guid nodeId, PromptTraceToggleRequest request) =>
        ApiResponse<PromptTraceDto>.Ok(trace.Set(nodeId, request.Enabled));

    [HttpDelete]
    public ActionResult<ApiResponse<PromptTraceDto>> Clear(Guid nodeId)
    {
        trace.Clear(nodeId);
        return ApiResponse<PromptTraceDto>.Ok(trace.Get(nodeId));
    }
}
