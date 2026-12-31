using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class PendingQuestionStore
{
    public PendingQuestion? TryTakeNative(string sessionId, Guid projectId, NativeChoiceClient client, string toolUseId, NativeChoiceAnswer answer)
    {
        var pending = FindNative(sessionId, projectId, client, toolUseId);
        // Permissions use TryDecision and a compare-and-swap transition, never the free-text question path.
        if (pending is null || pending.Question.Approval is not null) return null;

        if (answer.Option is { } option)
        {
            if (answer.Text is not null || option < 1 || option > pending.NativeChoice!.Options.Count) return null;
        }
        else if (answer.Text is null || answer.Text.AsSpan().Trim().Length is 0 or > 4096)
        {
            return null;
        }

        // A replacement or a concurrent answer can win after lookup. Never remove the new entry or retry the claim.
        return _bySession.TryRemove(new KeyValuePair<string, PendingQuestion>(sessionId, pending)) ? pending : null;
    }
}
