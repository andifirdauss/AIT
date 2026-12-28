using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    private static void CheckSkillCount(string name, IEnumerable<Guid> personal, IEnumerable<Guid> shared)
    {
        if (personal.Union(shared).Count() > MaxSkillsPerNode)
            throw new AppValidationException(Lang.T($"Node '{name}' melebihi batas {MaxSkillsPerNode} skill unik. Kurangi skill pribadi atau grup.",
                $"Node '{name}' exceeds the limit of {MaxSkillsPerNode} unique skills. Remove personal or group skills."));
    }
}
