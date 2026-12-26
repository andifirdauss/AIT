using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/nodes/executor-routing")]
public class ExecutorRoutingController(IExecutorRouting routing) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<ExecutorRoutingReportDto>>> Get([FromQuery] Guid? projectId, CancellationToken cancellationToken) =>
        ApiResponse<ExecutorRoutingReportDto>.Ok(await routing.GetAsync(projectId, cancellationToken));

    [HttpPut]
    public async Task<ActionResult<ApiResponse<string>>> SetMode(SaveExecutorRoutingRequest request, CancellationToken cancellationToken)
    {
        await routing.SetModeAsync(request.Mode, cancellationToken);
        return ApiResponse<string>.Ok(request.Mode, Lang.T("Mode pemilihan Executor disimpan.", "Executor routing mode saved."));
    }
}
