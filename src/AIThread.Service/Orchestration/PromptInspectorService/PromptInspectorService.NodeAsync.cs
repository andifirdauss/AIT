using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class PromptInspectorService
{
    private async Task<AiNode> NodeAsync(Guid id, CancellationToken cancellationToken) =>
        await nodes.GetNodeAsync(id, cancellationToken) ?? throw new AppValidationException(Lang.T("Node tidak ditemukan.", "Node not found."));
}
