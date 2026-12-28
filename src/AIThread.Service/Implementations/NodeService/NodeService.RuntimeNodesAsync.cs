using AIThread.Common.Entities;
using AIThread.Common.Enums;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    // Inside a turn load the whole pipeline and its fallback chains once. Standalone lookups (e.g.
    // background jobs) only need their own node or role. Never track or save the inherited skills.
    private async Task<List<AiNode>> RuntimeNodesAsync(NodeRole? role, Guid? nodeId, CancellationToken cancellationToken)
    {
        using var lease = await LockConfigurationAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var selection = await ReadSelectionAsync(db, cancellationToken);
        IQueryable<AiNode> query = db.Nodes.AsNoTrackingWithIdentityResolution();
        if (nodeId.HasValue) query = query.Where(n => n.Id == nodeId);
        else
        {
            if (role.HasValue) query = query.Where(n => n.Role == role);
            var ids = selection?.Priorities.Keys.ToArray();
            if (role.HasValue)
                query = ids is null ? query.Where(n => n.IsActive) : query.Where(n => ids.Contains(n.Id));
            else
            {
                var backups = db.Nodes.Where(n => n.FallbackNodeId != null).Select(n => n.FallbackNodeId);
                query = ids is null ? query.Where(n => n.IsActive || backups.Contains(n.Id))
                    : query.Where(n => ids.Contains(n.Id) || backups.Contains(n.Id));
            }
        }
        if (selection is null) return await WithDetails(query).OrderBy(n => n.Priority).ThenBy(n => n.Name).ToListAsync(cancellationToken);
        var nodes = await WithDetails(query).ToListAsync(cancellationToken);
        foreach (var node in nodes)
        {
            foreach (var delegation in node.ToolDelegations)
                if (delegation.ToolsNode is { } tools) tools.IsActive = selection.Priorities.ContainsKey(tools.Id);
            node.IsActive = selection.Priorities.TryGetValue(node.Id, out var priority);
            if (!node.IsActive) continue;
            node.Priority = priority;
            // A removed personal skill can leave a gap in Order, so append after the last order, not Count.
            var order = node.Skills.Count == 0 ? 0 : node.Skills.Max(s => s.Order) + 1;
            foreach (var skill in selection.Skills)
                if (!node.Skills.Any(s => s.SkillId == skill.Id))
                    node.Skills.Add(new NodeSkill { AiNodeId = node.Id, SkillId = skill.Id, Skill = skill, Order = order++ });
        }
        nodes.Sort((left, right) => left.Priority != right.Priority ? left.Priority.CompareTo(right.Priority)
            : StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
        return nodes;
    }
}
