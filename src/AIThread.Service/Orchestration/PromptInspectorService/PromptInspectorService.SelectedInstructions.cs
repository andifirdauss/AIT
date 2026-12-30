using AIThread.Common.Entities;

namespace AIThread.Service.Orchestration;

public sealed partial class PromptInspectorService
{
    public string? SelectedInstructions(AiNode node)
    {
        return Instructions(node, Snapshot(node.Id), null);
    }
}
