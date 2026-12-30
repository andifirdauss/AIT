using AIThread.Common.DTOs;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadRegistry
{
    public ThreadTokenUsage? TokenUsage(Guid threadId) =>
        _running.TryGetValue(threadId, out var run) ? run.Usage?.Invoke() : null;
}
