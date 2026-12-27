using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public interface IRepoMemoryService
{
    Task<IReadOnlyList<RepoMemoryStatusDto>> StatusesAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<RepoMemoryStatusDto>> InboxStatusesAsync(CancellationToken cancellationToken);
    Task<TeamKnowledgeDto> TeamKnowledgeAsync(Guid projectId, CancellationToken cancellationToken);
    Task<RepoMemoryStatusDto> ScanAsync(Guid projectId, CancellationToken cancellationToken);
    Task<RepoMemoryStatusDto> DeepScanAsync(Guid projectId, CancellationToken cancellationToken);
    Task<string?> GetCliNoticeAsync(Guid projectId, CancellationToken cancellationToken);
    Task<RepoDraftDto?> DraftAsync(Guid projectId, CancellationToken cancellationToken);
    Task<RepoDraftDto> ReviewAsync(Guid projectId, RepoDraftReviewRequest request, CancellationToken cancellationToken);
    Task<RepoMemoryStatusDto> PublishAsync(Guid projectId, RepoDraftPublishRequest request, CancellationToken cancellationToken);
}
