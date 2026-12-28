using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    // Every node with the role of node id uses fallbackNodeId as its fallback; null clears them. One transaction, because
    // a chain of single updates would leave the role half connected when one of them fails. The fallback node itself keeps
    // its own fallback, so the chain may continue. Count = nodes changed; null = the node id is unknown.
    public async Task<int?> SetFallbackForRoleAsync(Guid id, Guid? fallbackNodeId, CancellationToken cancellationToken = default)
    {
        using var lease = await LockConfigurationAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var node = await db.Nodes.FirstOrDefaultAsync(n => n.Id == id, cancellationToken);
        if (node is null) return null;

        AiNode? target = null;
        if (fallbackNodeId is { } targetId)
        {
            if (targetId == node.Id) throw new AppValidationException(Lang.T("Node tidak bisa menjadi cadangan untuk dirinya sendiri.", "A node cannot be its own fallback."));
            target = await db.Nodes.FirstOrDefaultAsync(n => n.Id == targetId, cancellationToken);
            if (target is null) throw new AppValidationException(Lang.T("Node cadangan tidak ditemukan.", "Fallback node not found."));
            if (target.Role != node.Role)
                throw new AppValidationException(Lang.T($"Node cadangan harus ber-role {node.Role}, sedangkan '{target.Name}' ber-role {target.Role}.", $"The fallback node must have the {node.Role} role, but '{target.Name}' has the {target.Role} role."));
        }

        var nodes = await db.Nodes.ToListAsync(cancellationToken);
        var changed = 0;
        foreach (var sibling in nodes.Where(n => n.Role == node.Role && n.Id != fallbackNodeId))
        {
            if (sibling.FallbackNodeId == target?.Id) continue;
            sibling.FallbackNodeId = target?.Id;
            changed++;
        }
        ValidateChains(nodes);
        await db.SaveChangesAsync(cancellationToken);

        if (changed > 0)
        {
            eventBus.Publish(AppEvent.Create(AppEventTypes.NodeChanged, new { node.Id, action = "fallback" }));
            activityLog.Info("node", target is null
                ? Lang.T($"Node cadangan dilepas dari {changed} node ber-role {node.Role}.", $"The fallback node was dropped from {changed} nodes with the {node.Role} role.")
                : Lang.T($"Node {node.Role} '{target.Name}' dipakai sebagai node cadangan oleh {changed} node ber-role {node.Role}.", $"{node.Role} node '{target.Name}' is used as the fallback node by {changed} nodes with the {node.Role} role."));
        }
        return changed;
    }

    // Every chain must end: walking one may not come back to a node it already passed.
    private static void ValidateChains(IReadOnlyList<AiNode> nodes)
    {
        var links = nodes.ToDictionary(n => n.Id);
        foreach (var start in nodes)
        {
            var visited = new HashSet<Guid> { start.Id };
            var path = new List<string> { start.Name };
            for (var current = start.FallbackNodeId; current is { } id && links.TryGetValue(id, out var link); current = link.FallbackNodeId)
            {
                path.Add(link.Name);
                if (!visited.Add(id))
                {
                    path.Add(start.Name);
                    throw new AppValidationException(Lang.T($"Rantai cadangan berputar: {string.Join(" → ", path)}. Batalkan pilihan itu.", $"The fallback chain loops: {string.Join(" → ", path)}. Undo that choice."));
                }
            }
        }
    }
}
