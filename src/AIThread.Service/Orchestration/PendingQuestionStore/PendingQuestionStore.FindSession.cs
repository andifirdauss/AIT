namespace AIThread.Service.Orchestration;

public sealed partial class PendingQuestionStore
{
    public PendingQuestion? FindSession(string sessionId, Guid projectId) =>
        _bySession.TryGetValue(sessionId, out var pending) && pending.ProjectId == projectId &&
        pending.ExpiresAt > timeProvider.GetUtcNow().UtcDateTime ? pending : null;
}
