using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // Use the current node group, not a model name supplied by the chat or an old task row. A fallback can be inactive.
    private async Task<AiNode> BackupExecutorAsync(IReadOnlyList<AiNode> active, IReadOnlyList<ThreadTask> rows, CancellationToken token)
    {
        var failed = rows.Where(t => t.Status != ThreadTaskStatus.Succeeded && t.NodeId.HasValue).Select(t => t.NodeId).ToHashSet();
        foreach (var source in active.OrderByDescending(n => failed.Contains(n.Id)))
        {
            if (source.FallbackNodeId is not { } id || id == source.Id) continue;
            if (await nodeService.GetNodeAsync(id, token) is { Role: NodeRole.Executor } backup) return backup.ForFallbackDispatch();
        }
        throw new OrchestrationException(Lang.T("Belum ada Executor cadangan. Atur cadangan di menu Node atau pilih `ulangi`.",
            "No backup Executor configured. Set a fallback in the Node menu or choose `retry`."));
    }
}
