using AIThread.Common.Entities;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    // The shared lazy task flows to parallel planner tools and executors, not to unrelated requests.
    public IDisposable BeginTurn(CancellationToken cancellationToken = default)
    {
        var turn = new Turn(_turn, _turn.Value);
        _turn.Value = new Lazy<Task<List<AiNode>>>(() => RuntimeNodesAsync(null, null, cancellationToken));
        return turn;
    }
}
