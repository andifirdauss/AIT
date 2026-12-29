using AIThread.Common.Entities;
using AIThread.Service.CliBackend;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutionEngine
{
    private bool HasCapacity(IReadOnlyList<AiNode> executors)
    {
        foreach (var node in executors)
        {
            if (!node.IsActive || limiter.Available(node) == 0 || health.IsBlocked(node.Model)) continue;
            if (!CliModelId.TryParse(node.Model, out var model) || !_cli.TryGetValue(model.Tool, out var cli) || cli.AvailableProcesses > 0)
                return true;
        }
        return false;
    }
}
