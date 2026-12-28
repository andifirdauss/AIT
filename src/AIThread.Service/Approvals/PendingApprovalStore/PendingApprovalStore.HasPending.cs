namespace AIThread.Service.Approvals;

public sealed partial class PendingApprovalStore
{
    public bool HasPending(string? sessionId) => sessionId is not null && _bySession.TryGetValue(sessionId, out var pending)
        && pending.ExpiresAt > timeProvider.GetUtcNow().UtcDateTime;
}
