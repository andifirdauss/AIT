using AIThread.Service.Models;
using AIThread.Service.Orchestration;

namespace AIThread.Service.Interfaces;

public interface IPendingQuestionStore
{
    PendingQuestion Add(Guid threadId, Guid projectId, string sessionId, PlannerQuestion question, PlannerConversation conversation,
        NativeChoicePrompt? nativeChoice = null);

    PendingQuestion? FindNative(string sessionId, Guid projectId, NativeChoiceClient client, string toolUseId);

    PendingQuestion? TryTakeNative(string sessionId, Guid projectId, NativeChoiceClient client, string toolUseId, NativeChoiceAnswer answer);

    PendingQuestion? TryTake(string? sessionId, Guid projectId, out PendingQuestion? stale);

    bool TryTake(PendingQuestion pending);

    PendingQuestion? FindSession(string sessionId, Guid projectId);
    bool Replace(PendingQuestion pending, PendingQuestion next);
    string? BeginAllConfirmation(PendingQuestion pending);

    bool HasPending(string? sessionId);

    bool Remove(Guid threadId);

    // The question a thread waits on, without taking it (the thread page shows a permission request with buttons).
    PendingQuestion? Find(Guid threadId);

    IReadOnlyList<PendingQuestion> TakeExpired();
}
