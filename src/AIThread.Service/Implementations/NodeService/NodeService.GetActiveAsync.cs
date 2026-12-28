using AIThread.Common.Entities;
using AIThread.Common.Enums;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    public async Task<IReadOnlyList<AiNode>> GetActiveAsync(NodeRole role, CancellationToken cancellationToken = default)
    {
        if (_turn.Value is not { } turn) return await RuntimeNodesAsync(role, null, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return (await turn.Value).Where(n => n.Role == role && n.IsActive).ToList();
    }
}
