using AIThread.Common.Entities;
using AIThread.Service.Orchestration;

namespace AIThread.Service.Interfaces;

public interface INodeConcurrencyLimiter
{
    Task<NodeSlot> AcquireAsync(AiNode node, CancellationToken cancellationToken);

    int Available(AiNode node);
}
