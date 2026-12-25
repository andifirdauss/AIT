using System.Diagnostics;
using AIThread.Common.Entities;

namespace AIThread.Service.Orchestration;

public sealed partial class NodeConcurrencyLimiter
{
    public async Task<NodeSlot> AcquireAsync(AiNode node, CancellationToken cancellationToken)
    {
        var gate = GateFor(node);
        var start = Stopwatch.GetTimestamp();
        await gate.Semaphore.WaitAsync(cancellationToken);
        return new NodeSlot(node, gate.Semaphore, Stopwatch.GetElapsedTime(start));
    }
}
