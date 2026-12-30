using AIThread.Common.DTOs;
using AIThread.Service.Orchestration;

namespace AIThread.Service.Interfaces;

public interface IThreadRegistry
{
    int ActiveCount { get; }

    CancellationTokenSource Register(Guid threadId, CancellationToken externalToken, Func<ThreadTokenUsage?>? usage = null);

    ThreadTokenUsage? TokenUsage(Guid threadId);

    internal ProgressState? Progress(Guid threadId);

    void BindRequest(Guid requestId, Guid threadId);

    Guid? ResolveRequest(Guid requestId);

    CancellationTokenSource? TryRegister(Guid threadId, CancellationToken externalToken);

    bool IsRunning(Guid threadId);

    bool Cancel(Guid threadId);

    void Complete(Guid threadId);

    void Complete(Guid threadId, CancellationTokenSource registration);

    int CancelAll();

    Task<bool> WaitForIdleAsync(TimeSpan timeout, CancellationToken cancellationToken);
}
