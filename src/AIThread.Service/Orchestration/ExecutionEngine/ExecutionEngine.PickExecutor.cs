using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.CliBackend;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutionEngine
{
    // Take availability at dispatch, not when the history was loaded. Reserve immediately in the caller.
    private (AiNode Node, string Reason) PickExecutor(IReadOnlyList<AiNode> executors, string? mode, ExecutorKindDto? evidence, string action)
    {
        if (executors.Count == 1 && executors[0].IsActive) return (executors[0], "single");
        var adaptive = mode == ExecutorRoutingMode.Adaptive;
        var start = (int)((uint)(++_roundRobin) % (uint)executors.Count);
        var reason = evidence?.RecommendedNodeId is not null ? "inactive" : evidence?.Reason ?? "capacity";
        AiNode? best = null;
        (int Health, int Pressure, int Free, int Priority) bestRank = default;
        for (var offset = 0; offset < executors.Count; offset++)
        {
            var node = executors[(start + offset) % executors.Count];
            if (!node.IsActive) continue;
            var free = limiter.Available(node);
            var pressure = 0;
            if (adaptive)
            {
                if (CliModelId.TryParse(node.Model, out var id) && _cli.TryGetValue(id.Tool, out var engine))
                    free = Math.Min(free, engine.AvailableProcesses);
                foreach (var peer in executors)
                    if (peer.Id != node.Id && peer.IsActive && string.Equals(node.Model, peer.Model, StringComparison.OrdinalIgnoreCase))
                        pressure += Math.Max(0, peer.MaxConcurrency - limiter.Available(peer));
            }
            var blocked = health.IsBlocked(node.Model);
            var ready = !blocked;
            if (ready && (adaptive || node.Id == evidence?.RecommendedNodeId))
                ready = ExecutorAvailability.Ready(health.Get(node.Model).Status);
            if (evidence is not null && node.Id == evidence.RecommendedNodeId)
            {
                if (evidence.Reason is "tokens" or "finishEstimate" && evidence.FinishEstimates?.Any(e => e.NodeId == node.Id && e.Action == action) != true)
                    reason = "profile";
                else if (!ready) reason = "health";
                else if (free == 0) reason = "full";
                else if (adaptive) return (node, evidence.Reason);
                else reason = evidence.Reason;
            }
            // Capacity and recommendation keep the same slot / priority / rotation policy. In adaptive
            // mode a degraded node with room is a last resort, not preferred over another available node.
            var tier = blocked ? 3 : !adaptive ? 0 : free == 0 ? 2 : ready ? 0 : 1;
            var rank = (tier, pressure, -free, node.Priority);
            if (best is null || rank.CompareTo(bestRank) < 0)
            {
                best = node;
                bestRank = rank;
            }
        }
        return (best ?? throw new OrchestrationException(Lang.T("Tidak ada Executor aktif.", "No active executor.")), reason);
    }
}
