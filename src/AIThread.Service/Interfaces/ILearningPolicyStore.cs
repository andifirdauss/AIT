using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public sealed record LearningSettings(LearningPolicy Policy, LearningPolicy Global, bool HasOverride, bool CanOptIn);

public interface ILearningPolicyStore
{
    LearningPolicy Get(Guid projectId);
    // One scheduler snapshot, including explicit opt-outs. Guid.Empty always holds the global policy.
    IReadOnlyDictionary<Guid, LearningPolicy> GetAll();
    LearningSettings GetSettings(Guid? projectId);
    void Save(Guid? projectId, LearningPolicy policy, bool confirmPublishing = false);
    void Reset(Guid projectId);
    bool TryEnableBalanced(Guid projectId, bool background);
}
