using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/nodes/groups")]
public sealed class NodeGroupsController(INodeService nodes) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<NodeGroupDto>>> List(CancellationToken cancellationToken) =>
        ApiResponse<IReadOnlyList<NodeGroupDto>>.Ok(await nodes.GetGroupsAsync(cancellationToken));

    [HttpPost]
    public async Task<ApiResponse<NodeGroupDto>> Create(SaveNodeGroupRequest request, CancellationToken cancellationToken) =>
        ApiResponse<NodeGroupDto>.Ok(await nodes.CreateGroupAsync(request, cancellationToken));

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ApiResponse<NodeGroupDto>>> Update(Guid id, SaveNodeGroupRequest request, CancellationToken cancellationToken) =>
        await nodes.UpdateGroupAsync(id, request, cancellationToken) is { } group
            ? ApiResponse<NodeGroupDto>.Ok(group) : NotFound(ApiResponse<NodeGroupDto>.Fail(Missing));

    [HttpDelete("{id:guid}")]
    public async Task<ActionResult<ApiResponse<bool>>> Delete(Guid id, CancellationToken cancellationToken) =>
        await nodes.DeleteGroupAsync(id, cancellationToken)
            ? ApiResponse<bool>.Ok(true) : NotFound(ApiResponse<bool>.Fail(Missing));

    [HttpPut("active")]
    public async Task<ActionResult<ApiResponse<bool>>> Select(SelectNodeGroupRequest request, CancellationToken cancellationToken) =>
        await nodes.SelectGroupAsync(request.GroupId, cancellationToken)
            ? ApiResponse<bool>.Ok(true) : NotFound(ApiResponse<bool>.Fail(Missing));

    private static string Missing => Lang.T("Grup node tidak ditemukan.", "Node group not found.");
}
