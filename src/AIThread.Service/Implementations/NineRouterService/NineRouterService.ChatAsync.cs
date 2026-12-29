using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class NineRouterService
{
    public Task<ChatCompletionResult> ChatAsync(
        ChatCompletionRequest request,
        Func<string, Task>? onDelta = null,
        CancellationToken cancellationToken = default) =>
        request.IsolatedComparison
            ? CompareAsync(request, onDelta, cancellationToken)
            : _health.ExecuteAsync(request.Model, request.HealthTest, () => SendAsync(request, onDelta, cancellationToken), cancellationToken);
}
