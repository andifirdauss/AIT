using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // The thread page's answer to a permission request. A commit/push of a finished thread runs here and its result is
    // added to the thread's answer; a paused planner continues in the background as if the developer had replied in
    // the chat it came from. approval.changed of the thread tells other viewers (aithread chat) which thread goes on.
    public async Task<Guid> ApproveInBackgroundAsync(Guid threadId, ApprovalDecision decision, CancellationToken cancellationToken)
    {
        var approval = questions.Find(threadId)?.Question.Approval;
        if (approval?.Team is not null)
        {
            if (decision is not (ApprovalDecision.Once or ApprovalDecision.Deny or ApprovalDecision.WaitForTeam)
                && !(decision == ApprovalDecision.Independent && approval.Request.AllowIndependent)
                && !(decision == ApprovalDecision.SeparateBranch && approval.Request.SeparateBranch is not null))
                throw new AppValidationException(Lang.T("Pilihan benturan tidak tersedia.", "That overlap choice is unavailable."));
        }
        else if (decision is ApprovalDecision.WaitForTeam or ApprovalDecision.Independent or ApprovalDecision.SeparateBranch)
            throw new AppValidationException(Lang.T("Thread tidak menunggu keputusan benturan tim.", "The thread is not waiting for a team decision."));

        if (publishApprovals.TakeThread(threadId) is { } publish)
        {
            var published = await PublishOnThreadAsync(publish, decision, cancellationToken);
            ApprovalAnswered(threadId, publish.ProjectId, published);
            return published;
        }

        if (questions.Find(threadId) is not { Question.Approval: not null } pending)
            throw new AppValidationException(Lang.T("Thread ini tidak sedang menunggu izin.", "This thread is not waiting for permission."));

        ThreadSource source;
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
            source = await db.Threads.Where(t => t.Id == threadId).Select(t => t.Source).FirstOrDefaultAsync(cancellationToken);

        var reply = decision switch
        {
            ApprovalDecision.Once => "1", ApprovalDecision.Always => "2", ApprovalDecision.AlwaysPattern => "4", ApprovalDecision.AlwaysAll => "5",
            ApprovalDecision.WaitForTeam => "7", ApprovalDecision.Independent => "8", ApprovalDecision.SeparateBranch => "9", _ => "3"
        };
        var next = await StartInBackgroundAsync(new ThreadRequest(source, reply, null, null, null, pending.ProjectId, pending.SessionId), cancellationToken);
        ApprovalAnswered(threadId, pending.ProjectId, next);
        return next;
    }
}
