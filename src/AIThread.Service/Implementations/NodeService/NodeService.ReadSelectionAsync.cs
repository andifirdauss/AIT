using AIThread.Common.Entities;
using AIThread.Data.Context;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    // A group always has members. A single narrow query is enough in manual mode.
    private static async Task<Selection?> ReadSelectionAsync(AIThreadDbContext db, CancellationToken cancellationToken)
    {
        var members = await db.NodeGroupMembers.AsNoTracking().Where(m => db.SystemSettings
            .Any(s => s.Id == SystemSetting.SingletonId && s.ActiveNodeGroupId == m.GroupId)).ToListAsync(cancellationToken);
        if (members.Count == 0) return null;
        var groupId = members[0].GroupId;
        var skills = await db.NodeGroupSkills.AsNoTracking().Where(s => s.GroupId == groupId)
            .Include(s => s.Skill!).ThenInclude(s => s.SkillSource).OrderBy(s => s.Order).ToListAsync(cancellationToken);
        return new Selection(members.ToDictionary(m => m.NodeId, m => m.Priority), skills.Select(s => s.Skill!).ToList());
    }
}
