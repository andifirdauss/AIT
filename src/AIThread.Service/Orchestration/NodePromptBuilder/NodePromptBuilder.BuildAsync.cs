using AIThread.Common.Entities;

namespace AIThread.Service.Orchestration;

public sealed partial class NodePromptBuilder
{
    public async Task<string> BuildAsync(string basePrompt, AiNode node, CancellationToken cancellationToken, bool canReadFiles = false)
    {
        var settings = await settingService.GetRuntimeAsync(cancellationToken);
        return AgentPrompts.ComposeNode(basePrompt, node, inspector.SelectedInstructions(node), settings.SkillPromptMaxChars, paths.Root, canReadFiles);
    }
}
