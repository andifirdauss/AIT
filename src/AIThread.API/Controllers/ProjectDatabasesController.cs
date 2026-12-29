using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

// Connections selected by a project, and backups owned by that project.
[ApiController]
[Route("api/projects/{projectId:guid}")]
public class ProjectDatabasesController(IProjectDatabaseService databases) : ControllerBase
{
    [HttpGet("databases")]
    public async Task<ActionResult<ApiResponse<ProjectDatabaseChoicesDto>>> List(Guid projectId, CancellationToken cancellationToken) =>
        ApiResponse<ProjectDatabaseChoicesDto>.Ok(await databases.GetChoicesAsync(projectId, cancellationToken));

    [HttpPut("databases/{databaseId:guid}")]
    public async Task<ActionResult<ApiResponse<bool>>> Select(Guid projectId, Guid databaseId, CancellationToken cancellationToken)
    {
        await databases.SetSelectedAsync(projectId, databaseId, true, cancellationToken);
        return ApiResponse<bool>.Ok(true);
    }

    [HttpDelete("databases/{databaseId:guid}")]
    public async Task<ActionResult<ApiResponse<bool>>> Unselect(Guid projectId, Guid databaseId, CancellationToken cancellationToken)
    {
        await databases.SetSelectedAsync(projectId, databaseId, false, cancellationToken);
        return ApiResponse<bool>.Ok(true);
    }

    [HttpGet("databases/backups")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DatabaseBackupDto>>>> Backups(Guid projectId, CancellationToken cancellationToken) =>
        ApiResponse<IReadOnlyList<DatabaseBackupDto>>.Ok(await databases.GetBackupsAsync(projectId, cancellationToken));

    [HttpPost("databases/backups/{backupId:guid}/restore")]
    public async Task<ActionResult<ApiResponse<DatabaseRestoreResultDto>>> Restore(Guid projectId, Guid backupId, CancellationToken cancellationToken)
    {
        var result = await databases.RestoreBackupAsync(projectId, backupId, cancellationToken);
        return result.Success ? ApiResponse<DatabaseRestoreResultDto>.Ok(result, result.Message) : StatusCode(StatusCodes.Status409Conflict, ApiResponse<DatabaseRestoreResultDto>.Fail(result.Message));
    }
}
