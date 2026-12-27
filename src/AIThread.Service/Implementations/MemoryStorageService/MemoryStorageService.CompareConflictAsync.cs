using AIThread.Common.DTOs;
using AIThread.Common.Enums;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryStorageService
{
    public Task<MemoryConflictDto?> CompareConflictAsync(MemoryLevel level, string key, CancellationToken cancellationToken = default) =>
        ReviewConflictAsync(level, key, null, cancellationToken);
}
