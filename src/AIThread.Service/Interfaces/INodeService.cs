using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;

namespace AIThread.Service.Interfaces;

// Planner / executor / wrapper worker configuration.
public interface INodeService
{
    // Setup presets and profile transfer edit the manual configuration, never a group's overrides.
    Task<IReadOnlyList<NodeDto>> GetAllAsync(CancellationToken cancellationToken = default, bool manual = false);

    Task<IReadOnlyList<NodeGroupDto>> GetGroupsAsync(CancellationToken cancellationToken = default);
    Task<NodeGroupDto> CreateGroupAsync(SaveNodeGroupRequest request, CancellationToken cancellationToken = default);
    Task<NodeGroupDto?> UpdateGroupAsync(Guid id, SaveNodeGroupRequest request, CancellationToken cancellationToken = default);
    Task<bool> DeleteGroupAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> SelectGroupAsync(Guid? id, CancellationToken cancellationToken = default);

    // Keep the group selection stable across one execution, including late reviewer and tools-node calls.
    IDisposable BeginTurn(CancellationToken cancellationToken = default);

    Task<NodeDto?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<NodeDto> CreateAsync(SaveNodeRequest request, CancellationToken cancellationToken = default);

    Task<NodeDto?> UpdateAsync(Guid id, SaveNodeRequest request, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    // Makes fallbackNodeId the fallback of every node with the role of node id (null clears them). Count = how many
    // nodes changed; null = the node id is unknown.
    Task<int?> SetFallbackForRoleAsync(Guid id, Guid? fallbackNodeId, CancellationToken cancellationToken = default);

    // Active nodes of a role ordered by priority.
    Task<IReadOnlyList<AiNode>> GetActiveAsync(NodeRole role, CancellationToken cancellationToken = default);

    // A node with its skills whether active or not: the fallback a failing node hands its call to.
    Task<AiNode?> GetNodeAsync(Guid id, CancellationToken cancellationToken = default);

    Task<PipelineStatusDto> GetPipelineStatusAsync(CancellationToken cancellationToken = default);

    Task<NodeTestResultDto> TestAsync(Guid id, CancellationToken cancellationToken = default);
    Task<NodeTestResultDto> TestBackgroundAsync(string task, CancellationToken cancellationToken = default);
}
