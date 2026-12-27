using AIThread.Common.DTOs;
using AIThread.Common.Enums;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryStorageService
{
    public async Task<bool> ResolveConflictAsync(MemoryLevel level, string key, ResolveMemoryConflictRequest request, CancellationToken cancellationToken = default) =>
        await ReviewConflictAsync(level, key, request, cancellationToken) is not null;
}
