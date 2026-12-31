namespace AIThread.Service.Orchestration;

public sealed partial class PendingQuestionStore
{
    // Open the second dialog without consuming, extending or reviving the original permission.
    public bool Replace(PendingQuestion pending, PendingQuestion next) =>
        pending.ExpiresAt > timeProvider.GetUtcNow().UtcDateTime && next.ExpiresAt == pending.ExpiresAt &&
        next.ThreadId == pending.ThreadId && next.ProjectId == pending.ProjectId && next.SessionId == pending.SessionId &&
        next.Question == pending.Question && next.Conversation == pending.Conversation &&
        _bySession.TryUpdate(pending.SessionId, next, pending);
}
