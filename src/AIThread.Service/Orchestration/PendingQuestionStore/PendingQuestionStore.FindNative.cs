using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class PendingQuestionStore
{
    public PendingQuestion? FindNative(string sessionId, Guid projectId, NativeChoiceClient client, string toolUseId)
    {
        if (!_bySession.TryGetValue(sessionId, out var pending) ||
            !string.Equals(pending.SessionId, sessionId, StringComparison.Ordinal) ||
            pending.ProjectId != projectId || pending.NativeChoice is not { } choice || choice.Client != client ||
            choice.IsApproval != (pending.Question.Approval is not null) ||
            !string.Equals(choice.ToolUseId, toolUseId, StringComparison.Ordinal) ||
            pending.ExpiresAt <= timeProvider.GetUtcNow().UtcDateTime)
            return null;

        return pending;
    }
}
