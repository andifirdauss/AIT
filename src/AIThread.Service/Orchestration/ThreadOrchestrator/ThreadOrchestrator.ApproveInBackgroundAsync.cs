using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // The original thread page has no token. Bind its decision to the current permission before any async work;
    // like the workspace, it must never answer a later question or fall back to starting another thread.
    public Task<Guid> ApproveInBackgroundAsync(Guid threadId, ApprovalDecision decision, CancellationToken cancellationToken)
    {
        var token = questions.Find(threadId) is { Question.Approval: not null } pending
            ? pending.Token : publishApprovals.Find(threadId)?.Token;
        if (token is null)
            throw new AppValidationException(Lang.T("Thread ini tidak sedang menunggu izin.", "This thread is not waiting for permission."));
        return ReplyInBackgroundAsync(threadId, new(token, Decision: decision), cancellationToken);
    }
}
