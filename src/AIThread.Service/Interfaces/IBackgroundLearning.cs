using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public interface IBackgroundLearning
{
    // Probe just this opted-in checkout. A running scan, an open draft or an unavailable checkout can be retried later.
    Task<bool> CanLearnAsync(Guid projectId, CancellationToken cancellationToken);
    Task LearnAsync(Guid projectId, LearningPolicy policy, CancellationToken cancellationToken);
}
