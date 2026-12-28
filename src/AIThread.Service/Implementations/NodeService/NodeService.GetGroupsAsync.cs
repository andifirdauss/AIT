using AIThread.Common.DTOs;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    public async Task<IReadOnlyList<NodeGroupDto>> GetGroupsAsync(CancellationToken cancellationToken = default)
    {
        using var lease = await LockConfigurationAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var active = await ActiveGroupIdAsync(db, cancellationToken);
        return await db.NodeGroups.AsNoTracking().AsSplitQuery().OrderBy(g => g.Name)
            .Select(g => new NodeGroupDto(g.Id, g.Name, g.Notes, g.Id == active,
                g.Members.OrderBy(m => m.Priority).ThenBy(m => m.NodeId).Select(m => new NodeGroupMemberDto(m.NodeId, m.Priority)).ToList(),
                g.Skills.OrderBy(s => s.Order).Select(s => new NodeSkillDto(s.SkillId, s.Skill!.Name, s.Skill.Description, s.Skill.SkillSource!.Name)).ToList()))
            .ToListAsync(cancellationToken);
    }
}
