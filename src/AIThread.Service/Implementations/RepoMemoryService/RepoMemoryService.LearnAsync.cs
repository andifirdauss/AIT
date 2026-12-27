using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public async Task LearnAsync(Guid projectId, LearningPolicy policy, CancellationToken cancellationToken)
    {
        if (policy.Background && policy.Mode != "manual" && policies?.Get(projectId) == policy)
            await DeepScanAsync(projectId, policy, cancellationToken);
    }
}
