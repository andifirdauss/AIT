using AIThread.Common.DTOs;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadRegistry
{
    public CancellationTokenSource Register(Guid threadId, CancellationToken externalToken, Func<ThreadTokenUsage?>? usage = null)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        _running[threadId] = new(source, usage);
        return source;
    }
}
