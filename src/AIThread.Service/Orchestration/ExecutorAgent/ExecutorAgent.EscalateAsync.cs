using AIThread.Common.Entities;
using AIThread.Common.Enums;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorAgent
{
    // Use only the configured same-role fallback (including a dedicated inactive backup), never the planner or
    // another active executor. This takes an existing correction slot, not an extra model call.
    private async Task<AiNode?> EscalateAsync(ExecutorJob job, AiNode node, RecoveryCause cause, bool repeated,
        CancellationToken cancellationToken)
    {
        if (node.Role != NodeRole.Executor || node.FallbackNodeId is not { } id || id == node.Id || id == job.InitialSlot.Node.Id
            || !repeated && cause != RecoveryCause.Truncated) return null;
        var backup = await nodes.GetNodeAsync(id, cancellationToken);
        if (backup is null || backup.Role != node.Role || backup.Id != id
            || !repeated && backup.MaxTokens <= node.MaxTokens) return null;

        cancellationToken.ThrowIfCancellationRequested();
        if (job.OnSwitch is not null)
            await job.OnSwitch(new NodeSwitch(node, backup, null) { CorrectionReason = ExecutorRecovery.Reason(cause) });
        ThreadBenchmark.Current?.Fallback(node, backup);
        return backup;
    }
}
