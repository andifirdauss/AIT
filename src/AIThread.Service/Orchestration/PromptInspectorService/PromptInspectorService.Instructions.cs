using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class PromptInspectorService
{
    private static string? Instructions(AiNode node, NodeRevisions entry, Guid? revision) => (revision ?? entry.Active) switch
    {
        null => node.SystemPrompt,
        var id when id == Guid.Empty => null,
        var id => entry.Revisions.FirstOrDefault(r => r.Id == id)?.Instructions
            ?? throw new AppValidationException(Lang.T("Revisi prompt tidak ditemukan pada node ini.", "Prompt revision not found on this node."))
    };
}
