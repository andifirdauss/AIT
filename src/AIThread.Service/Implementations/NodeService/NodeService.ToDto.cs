using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Service.Orchestration;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    private static NodeDto ToDto(AiNode n, IReadOnlyDictionary<Guid, string> names, Selection? selection) => new(
        n.Id, n.Name, n.Role, n.Model, n.Temperature, n.MaxTokens, n.MaxConcurrency,
        selection?.Priorities.GetValueOrDefault(n.Id, n.Priority) ?? n.Priority, n.SystemPrompt,
        selection?.Priorities.ContainsKey(n.Id) ?? n.IsActive, n.CreatedAt, n.UpdatedAt,
        n.Skills.OrderBy(s => s.Order).Where(s => s.Skill is not null)
            .Select(s => new NodeSkillDto(s.SkillId, s.Skill!.Name, s.Skill.Description, s.Skill.SkillSource?.Name ?? string.Empty))
            .ToList(),
        n.FallbackNodeId,
        n.FallbackNodeId is { } id && names.TryGetValue(id, out var name) ? name : null,
        n.ToolDelegations
            .OrderBy(d => PlannerTools.Delegable.IndexOf(d.Tool))
            .Select(d => new ToolDelegationDto(d.Tool, d.ToolsNodeId, d.ToolsNode?.Name ?? string.Empty,
                selection?.Priorities.ContainsKey(d.ToolsNodeId) ?? d.ToolsNode?.IsActive ?? false))
            .ToList(),
        n.AutoTesting,
        n.DirectRead,
        n.DirectReadPercent,
        selection is null ? null : n.IsActive,
        selection is null ? null : n.Priority,
        selection is not null && selection.Priorities.ContainsKey(n.Id)
            ? selection.Skills.Where(s => n.Skills.All(personal => personal.SkillId != s.Id))
                .Select(s => new NodeSkillDto(s.Id, s.Name, s.Description, s.SkillSource?.Name ?? string.Empty)).ToList()
            : []);
}
