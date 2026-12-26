using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/projects/{projectId:guid}/team")]
public sealed class TeamActivityController(ITeamActivityService team) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<TeamOverviewDto>>> List(Guid projectId, CancellationToken cancellationToken) =>
        await team.ListAsync(projectId, cancellationToken) is { } overview ? ApiResponse<TeamOverviewDto>.Ok(overview)
            : NotFound(ApiResponse<TeamOverviewDto>.Fail(Lang.T("Project tidak ditemukan.", "Project not found.")));
}
