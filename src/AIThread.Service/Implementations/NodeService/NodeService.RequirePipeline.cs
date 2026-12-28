using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    private static void RequirePipeline(IEnumerable<NodeRole> roles)
    {
        var missing = new[] { NodeRole.Planner, NodeRole.Executor, NodeRole.Wrapper }.Except(roles).ToArray();
        if (missing.Length > 0)
            throw new AppValidationException(Lang.T($"Grup aktif memerlukan node untuk peran: {string.Join(", ", missing)}.",
                $"The active group needs nodes for these roles: {string.Join(", ", missing)}."));
    }
}
