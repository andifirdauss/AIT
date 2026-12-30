using AIThread.Common.Localization;
using AIThread.Service.CliBackend;
using AIThread.Service.Models;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class NineRouterService
{
    private async Task<ChatCompletionResult> SendAsync(ChatCompletionRequest request, Func<string, Task>? onDelta, CancellationToken cancellationToken)
    {
        var settings = await settingService.GetRuntimeAsync(cancellationToken);
        // Mask before either transport sees the prompt, including on retries.
        secrets.RedactMessages(request.Messages);
        var emitted = false;
        Func<string, Task>? trackedDelta = onDelta is null
            ? null
            : async delta =>
            {
                emitted = true;
                await onDelta(delta);
            };

        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (CliModelId.TryParse(request.Model, out var cliModel))
                {
                    if (cliModels is null) throw new NineRouterException(Lang.T($"Model CLI '{request.Model}' tidak tersedia di proses ini.", $"CLI model '{request.Model}' is not available in this process."), 400);
                    return await cliModels.ChatAsync(cliModel, request,
                        new CliCallLimits(TimeSpan.FromSeconds(Math.Max(30, settings.RequestTimeoutSeconds)), _stallTimeout), trackedDelta, cancellationToken);
                }
                return await SendChatAsync(settings, request, trackedDelta, cancellationToken, attempt);
            }
            catch (NineRouterException ex) when (ex.IsTransient && !request.HealthTest && attempt < maxAttempts && !emitted && !cancellationToken.IsCancellationRequested
                                                 && !_health.IsBlocked(request.Model) && RetryDelay(ex, attempt) is { } delay)
            {
                logger.LogWarning("9router call to {Model} failed (attempt {Attempt}), retrying in {Delay}s: {Message}",
                    request.Model, attempt, delay.TotalSeconds, ex.Message);
                await Task.Delay(delay, cancellationToken);
                // A parallel request may have suspended this model while this call was backing off.
                _health.ThrowIfBlocked(request.Model);
            }
        }
    }
}
