namespace AIThread.Service.Orchestration;

public sealed partial class PendingQuestionStore
{
    public bool HasPending(string? sessionId) => sessionId is not null && _bySession.TryGetValue(sessionId, out var pending)
        && pending.ExpiresAt > timeProvider.GetUtcNow().UtcDateTime;
}
