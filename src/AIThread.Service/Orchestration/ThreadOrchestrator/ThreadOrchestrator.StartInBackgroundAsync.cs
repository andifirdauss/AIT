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

            prepared = await PrepareOrResumeAsync(Redacted(request), cancellationToken);
        }
        _ = Task.Run(() => ExecuteAsync(prepared, NullThreadObserver.Instance, lifetime.ApplicationStopping), CancellationToken.None);
        return prepared.Thread.Id;
    }
}
