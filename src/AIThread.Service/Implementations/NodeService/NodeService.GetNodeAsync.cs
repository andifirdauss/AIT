using AIThread.Common.Entities;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    public async Task<AiNode?> GetNodeAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_turn.Value is { } turn) return (await turn.Value).FirstOrDefault(n => n.Id == id);
        return (await RuntimeNodesAsync(null, id, cancellationToken)).SingleOrDefault();
    }
}
