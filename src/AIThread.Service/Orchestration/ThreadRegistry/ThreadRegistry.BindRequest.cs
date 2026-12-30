using Microsoft.Extensions.Caching.Memory;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadRegistry
{
    public void BindRequest(Guid requestId, Guid threadId)
    {
        lock (_requests)
        {
            // Replayed metadata must not redirect a different window's existing monitor.
            if (!_requests.TryGetValue(requestId, out _))
                _requests.Set(requestId, threadId, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) });
        }
    }
}
