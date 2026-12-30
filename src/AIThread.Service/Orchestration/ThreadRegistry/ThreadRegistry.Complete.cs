namespace AIThread.Service.Orchestration;

public sealed partial class ThreadRegistry
{
    // An inline answer may register a new run before the paused run returns. Leave that new handle intact.
    public void Complete(Guid threadId, CancellationTokenSource registration)
    {
        if (_running.TryGetValue(threadId, out var current) && current.Cancellation == registration &&
            _running.TryRemove(new KeyValuePair<Guid, Registration>(threadId, current))) registration.Dispose();
    }

    public void Complete(Guid threadId)
    {
        if (_running.TryRemove(threadId, out var source)) source.Cancellation.Dispose();
    }
}
