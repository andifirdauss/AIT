using AIThread.Service.Git;
using AIThread.Service.Models;

namespace AIThread.Service.Approvals;

public sealed partial class PendingApprovalStore
{
    // A newer request of the same chat replaces the older one.
    public PendingPublish Ask(string sessionId, Guid projectId, Guid threadId, ApprovalRequest request, PublishJob job, IReadOnlyList<Guid> sourceThreadIds,
        NativeChoicePrompt? nativeChoice = null)
    {
        var pending = new PendingPublish(threadId, projectId, sessionId, request, job, sourceThreadIds, timeProvider.GetUtcNow().UtcDateTime + Lifetime)
            { NativeChoice = nativeChoice };
        _bySession[sessionId] = pending;
        return pending;
    }
}
