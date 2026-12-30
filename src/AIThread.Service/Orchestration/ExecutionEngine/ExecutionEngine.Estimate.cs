using AIThread.Common.DTOs;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutionEngine
{
    // FinishEstimates already requires independent, successful threads per active node/action. Do not use
    // legacy kind-only averages, pooled headlines or the descriptive means for sparse profiles.
    private static long? Estimate(ExecutorKindDto? evidence, string? mode)
    {
        if (evidence is not { Profile: { Language: not "unknown" } profile, Kind: not "other", FinishEstimates.Count: > 0 })
            return null;

        long total = 0;
        var count = 0;
        foreach (var estimate in evidence.FinishEstimates)
        {
            if (estimate.Action != profile.Action) continue;
            if (mode == ExecutorRoutingMode.Adaptive && estimate.NodeId == evidence.RecommendedNodeId)
                return estimate.DurationMs;
            total += estimate.DurationMs;
            count++;
        }
        // Without an adaptive preference every eligible node has equal weight. Live capacity and health
        // still decide the actual assignment, not the prediction made when this batch arrived.
        return count == 0 ? null : total / count;
    }
}
