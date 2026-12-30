using System.Text;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class PromptInspectorService
{
    public async Task<PromptInspectorDto> PreviewAsync(Guid nodeId, Guid? revision, CancellationToken cancellationToken)
    {
        var node = await NodeAsync(nodeId, cancellationToken);
        var runtime = await settings.GetRuntimeAsync(cancellationToken);
        var entry = Snapshot(nodeId);
        var selected = Instructions(node, entry, revision);
        var planner = node.Role == NodeRole.Planner;
        var sections = new List<PromptSectionDto>(4);
        Add("built-in", AgentPrompts.RolePrompt(node.Role));
        Add("runtime", (planner ? AgentPrompts.PlannerRuntime([], false, node.AutoTesting, null, null) : "") + AgentPrompts.TrustBoundary);
        Add("custom", AgentPrompts.NodeInstructions(selected));
        Add("skills", AgentPrompts.SkillInstructions(node, runtime.SkillPromptMaxChars, paths.Root, planner || node.Role == NodeRole.ToolsNode));
        var effective = string.Concat(sections.Select(section => section.Text));
        var warnings = new List<string>
        {
            Lang.T("Pratinjau role utama. Konteks proyek, pengaturan per thread, tool, dan prompt tugas khusus hanya terlihat pada panggilan aktual.",
                "Primary role preview. Project context, per-thread settings, tools, and specialized task prompts are only visible on actual calls.")
        };
        warnings.AddRange(Conflicts(selected));
        foreach (var skill in node.Skills.Select(s => s.Skill).OfType<AIThread.Common.Entities.Skill>())
            foreach (var warning in Conflicts(skill.Content))
                warnings.Add($"{Mask(skill.Name)}: {warning}");
        var revisions = entry.Revisions.Select(r => r with { Label = Mask(r.Label), Instructions = Mask(r.Instructions) }).ToArray();
        return new(node.Id, node.Role, Mask(node.Model), effective, sections, sections.Sum(s => s.EstimatedTokens), warnings, revisions, entry.Active);

        void Add(string kind, string text)
        {
            if (text.Length == 0) return;
            var masked = Mask(text);
            sections.Add(new(kind, masked, (Encoding.UTF8.GetByteCount(masked) + 3) / 4));
        }
    }
}
