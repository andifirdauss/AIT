using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    public async Task<NodeGroupDto> CreateGroupAsync(SaveNodeGroupRequest request, CancellationToken cancellationToken = default) =>
        (await SaveGroupAsync(null, request, cancellationToken))!;
}
