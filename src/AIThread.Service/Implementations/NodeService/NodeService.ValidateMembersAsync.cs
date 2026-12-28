using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    private static async Task ValidateMembersAsync(AIThreadDbContext db, HashSet<Guid> members, Guid[] skills, bool active, CancellationToken cancellationToken)
    {
        var nodes = await db.Nodes.Where(n => members.Contains(n.Id))
            .Select(n => new { n.Name, n.Role, Skills = n.Skills.Select(s => s.SkillId).ToList() }).ToListAsync(cancellationToken);
        if (nodes.Count != members.Count)
            throw new AppValidationException(Lang.T("Ada node yang tidak ditemukan. Muat ulang daftar node.", "A node was not found. Reload the node list."));
        if (active) RequirePipeline(nodes.Select(n => n.Role));
        foreach (var node in nodes) CheckSkillCount(node.Name, node.Skills, skills);
    }
}
