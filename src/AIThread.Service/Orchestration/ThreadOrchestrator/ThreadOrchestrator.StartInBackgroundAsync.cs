using AIThread.Common.Chat;
using AIThread.Common.Localization;
using AIThread.Service.Approvals;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    public async Task<Guid> StartInBackgroundAsync(ThreadRequest request, CancellationToken cancellationToken)
    {
        PreparedThread prepared;
        if (request.InteractiveWorkspace)
        {
            // A workspace follow-up is a new turn, never an implicit answer (even if its entire text is "1").
            if (questions.HasPending(request.SessionId) || publishApprovals.HasPending(request.SessionId))
                throw new OrchestrationException(Lang.T("Jawab pertanyaan atau permintaan izin yang masih terbuka terlebih dahulu.",
                    "Answer the pending question or permission request first."));
            prepared = await PrepareAsync(Redacted(request), cancellationToken);
        }
        else
        {
            // "1" / "2" / "3" (Telegram) right after a thread asked to commit/push: the result is added to that thread.
            if (publishApprovals.TakeAsk(request.SessionId, request.ProjectId) is { } publish && ApprovalReply.Parse(request.Prompt) is { } decision)
                return await PublishOnThreadAsync(publish, decision, cancellationToken);

            // `aithread chat` follows the existing thread by id; no new planner turn or replayed tool calls.
            if (ChatSessionKey.IsValid(request.SessionId) && request.Images is not { Count: > 0 } && !questions.HasPending(request.SessionId)
                && RetryReply.Parse(request.Prompt) is { } action)
            {
                if (await RetryableSessionThreadAsync(request, cancellationToken) is { } retry)
                {
                    if (action == RecoveryAction.Keep) return await KeepChangesAsync(retry, request, cancellationToken);
                    var chat = Redacted(request);
                    var work = await PrepareRetryAsync(retry, lifetime.ApplicationStopping, cancellationToken, action == RecoveryAction.Backup, chat);
                    _ = Task.Run(() => ExecuteRetryAsync(work, NullThreadObserver.Instance, chat), CancellationToken.None);
                    return retry;
                }
                if (action != RecoveryAction.Retry) throw new AppValidationException(RetryReply.Unavailable);
            }

            if (await ConfirmAllFromChatAsync(request, NullThreadObserver.Instance, cancellationToken) is { } confirmation)
                return confirmation.ThreadId;
            prepared = await PrepareOrResumeAsync(Redacted(request), cancellationToken);
        }
        _ = Task.Run(() => ExecuteAsync(prepared, NullThreadObserver.Instance, lifetime.ApplicationStopping), CancellationToken.None);
        return prepared.Thread.Id;
    }
}
