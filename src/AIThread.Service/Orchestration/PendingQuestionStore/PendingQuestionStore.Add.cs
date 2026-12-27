using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class PendingQuestionStore
{
    public PendingQuestion Add(Guid threadId, Guid projectId, string sessionId, PlannerQuestion question, PlannerConversation conversation,
        NativeChoicePrompt? nativeChoice = null)
    {
        var pending = new PendingQuestion(threadId, projectId, sessionId, question, conversation, timeProvider.GetUtcNow().UtcDateTime + Lifetime)
        {
            NativeChoice = nativeChoice
        };
        _bySession[sessionId] = pending;
        return pending;
    }
}
