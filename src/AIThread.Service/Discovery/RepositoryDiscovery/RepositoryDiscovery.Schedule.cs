using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    public void Schedule(Guid id)
    {
        if (_waiting.TryAdd(id, 0)) _queue.Writer.TryWrite(id);
    }
}
