using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    public Task<NodeGroupDto?> UpdateGroupAsync(Guid id, SaveNodeGroupRequest request, CancellationToken cancellationToken = default) =>
        SaveGroupAsync(id, request, cancellationToken);
}
