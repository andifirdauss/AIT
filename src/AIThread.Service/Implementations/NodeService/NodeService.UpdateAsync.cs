using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    public async Task<NodeDto?> UpdateAsync(Guid id, SaveNodeRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        using var lease = await LockConfigurationAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var node = await WithDetails(db.Nodes).FirstOrDefaultAsync(n => n.Id == id, cancellationToken);
        if (node is null) return null;

        var selection = await ReadSelectionAsync(db, cancellationToken);
        var previousRole = node.Role;
        Apply(node, request);
        await ValidateFallbackAsync(db, node, cancellationToken);
        await ApplySkillsAsync(db, node, request.SkillIds, cancellationToken);
        if (selection is not null && selection.Priorities.ContainsKey(id))
        {
            CheckSkillCount(node.Name, node.Skills.Select(s => s.SkillId), selection.Skills.Select(s => s.Id));
            if (previousRole != node.Role)
            {
                var members = selection.Priorities.Keys.ToArray();
                var roles = await db.Nodes.Where(n => members.Contains(n.Id) && n.Id != id).Select(n => n.Role).ToListAsync(cancellationToken);
                RequirePipeline(roles.Append(node.Role));
            }
        }
        await ApplyDelegationsAsync(db, node, request.ToolDelegations, cancellationToken);
        node.UpdatedAt = DateTime.UtcNow;

        // A node that changes role can no longer back up nodes of its old role, nor run tools for planners.
        var released = 0;
        var toolsReleased = 0;
        if (previousRole != node.Role)
        {
            var dependents = await db.Nodes.Where(n => n.FallbackNodeId == node.Id).ToListAsync(cancellationToken);
            foreach (var dependent in dependents) dependent.FallbackNodeId = null;
            released = dependents.Count;
            if (previousRole == NodeRole.ToolsNode) toolsReleased = await ReleaseDelegationsAsync(db, node.Id, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);

        eventBus.Publish(AppEvent.Create(AppEventTypes.NodeChanged, new { node.Id, action = "updated" }));
        var names = await FallbackNamesAsync(db, node, cancellationToken);
        activityLog.Info("node", Lang.T($"Node {node.Role} '{node.Name}' diperbarui ({node.Model}){SkillNote(node)}{DelegationNote(node)}{FallbackNote(node, names)}.", $"{node.Role} node '{node.Name}' updated ({node.Model}){SkillNote(node)}{DelegationNote(node)}{FallbackNote(node, names)}.") +
                                 (released > 0 ? Lang.T($" {released} node lain tidak lagi memakainya sebagai cadangan karena role berubah.", $" {released} other nodes no longer use it as a fallback because the role changed.") : string.Empty) +
                                 (toolsReleased > 0 ? Lang.T($" {toolsReleased} delegasi tool planner dilepas dan kembali dijalankan planner.", $" {toolsReleased} planner tool delegations released; the planner runs them again.") : string.Empty));
        return ToDto(node, names, selection);
    }
}
