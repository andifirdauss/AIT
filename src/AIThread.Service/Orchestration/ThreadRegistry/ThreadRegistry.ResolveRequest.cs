using Microsoft.Extensions.Caching.Memory;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadRegistry
{
    public Guid? ResolveRequest(Guid requestId) =>
        _requests.TryGetValue(requestId, out Guid id) ? id : null;
}
