using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/databases")]
public class DatabasesController(IProjectDatabaseService databases) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ProjectDatabaseDto>>>> List(CancellationToken cancellationToken) =>
        ApiResponse<IReadOnlyList<ProjectDatabaseDto>>.Ok(await databases.GetAllAsync(cancellationToken));

    [HttpPost]
    public async Task<ActionResult<ApiResponse<ProjectDatabaseDto>>> Create(SaveProjectDatabaseRequest request, CancellationToken cancellationToken) =>
        ApiResponse<ProjectDatabaseDto>.Ok(await databases.CreateAsync(request, cancellationToken));

    [HttpPut("{databaseId:guid}")]
    public async Task<ActionResult<ApiResponse<ProjectDatabaseDto>>> Update(Guid databaseId, SaveProjectDatabaseRequest request, CancellationToken cancellationToken) =>
        ApiResponse<ProjectDatabaseDto>.Ok(await databases.UpdateAsync(databaseId, request, cancellationToken));

    [HttpDelete("{databaseId:guid}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid databaseId, CancellationToken cancellationToken)
    {
        await databases.DeleteAsync(databaseId, cancellationToken);
        return ApiResponse<bool>.Ok(true, Lang.T("Koneksi dihapus beserta backup-nya.", "Connection deleted with its backups."));
    }

    [HttpPost("test")]
    public async Task<ActionResult<ApiResponse<DatabaseTestResultDto>>> Test(TestProjectDatabaseRequest request, CancellationToken cancellationToken) =>
        ApiResponse<DatabaseTestResultDto>.Ok(await databases.TestAsync(request, cancellationToken));
}
