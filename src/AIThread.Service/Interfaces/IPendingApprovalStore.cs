using AIThread.Service.Approvals;
using AIThread.Service.Git;
using AIThread.Service.Models;

namespace AIThread.Service.Interfaces;

// Commit/push requests of finished threads waiting for the developer's permission (in memory only).
public interface IPendingApprovalStore
{
    PendingPublish Ask(string sessionId, Guid projectId, Guid threadId, ApprovalRequest request, PublishJob job, IReadOnlyList<Guid> sourceThreadIds,
        NativeChoicePrompt? nativeChoice = null);

    PendingPublish? FindNative(string sessionId, Guid projectId, NativeChoiceClient client, string toolUseId);

    PendingPublish? TakeAsk(string? sessionId, Guid projectId);

    bool TakeThread(PendingPublish pending);

    bool HasPending(string? sessionId);

    PendingPublish? Find(Guid threadId);
}
