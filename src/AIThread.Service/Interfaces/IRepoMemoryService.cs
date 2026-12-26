using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public interface IRepoMemoryService
{
    Task<IReadOnlyList<RepoMemoryStatusDto>> StatusesAsync(CancellationToken cancellationToken);
    Task<RepoMemoryStatusDto> ScanAsync(Guid projectId, CancellationToken cancellationToken);
    Task<string?> GetCliNoticeAsync(Guid projectId, CancellationToken cancellationToken);
}
