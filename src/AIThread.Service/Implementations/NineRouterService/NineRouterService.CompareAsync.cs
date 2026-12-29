using AIThread.Common.Localization;
using AIThread.Service.CliBackend;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class NineRouterService
{
    // Read the normal health gate, but do not probe a suspended model, change health, retry a failure,
    // start a CLI, or ask the provider to join a cached thread. This sample must stand on its own.
    private async Task<ChatCompletionResult> CompareAsync(ChatCompletionRequest request, Func<string, Task>? onDelta,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = await settingService.GetRuntimeAsync(cancellationToken);
        if (!secrets.Enabled || CliModelId.IsCli(request.Model) || request.Tools != null || request.PromptCacheKey != null)
            throw new NineRouterException(Lang.T("Permintaan perbandingan tidak aman.", "Unsafe comparison request."), 400);
        secrets.RedactMessages(request.Messages);
        _health.ThrowIfBlocked(request.Model);
        return await SendChatAsync(settings, request, onDelta, cancellationToken);
    }
}
