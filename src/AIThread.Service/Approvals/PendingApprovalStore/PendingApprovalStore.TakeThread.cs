namespace AIThread.Service.Approvals;

public sealed partial class PendingApprovalStore
{
    // Remove only the request the developer saw, never a replacement for the same thread or session.
    public bool TakeThread(PendingPublish pending) =>
        pending.ExpiresAt > timeProvider.GetUtcNow().UtcDateTime &&
        _bySession.TryRemove(new KeyValuePair<string, PendingPublish>(pending.SessionId, pending));
}
