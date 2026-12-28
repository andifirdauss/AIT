namespace AIThread.Service.Orchestration;

public sealed partial class ThreadRegistry
{
    // An inline answer may register a new run before the paused run returns. Leave that new handle intact.
    public void Complete(Guid threadId, CancellationTokenSource registration)
    {
        if (_running.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(threadId, registration))) registration.Dispose();
    }

    public void Complete(Guid threadId)
    {
        if (_running.TryRemove(threadId, out var source)) source.Dispose();
    }
}
