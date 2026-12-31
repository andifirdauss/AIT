using System.Globalization;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Approvals;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    public async Task<Guid> ReplyInBackgroundAsync(Guid threadId, ThreadInteractionReply reply, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(reply.Token))
            throw new AppValidationException(Lang.T("Token pertanyaan wajib diisi.", "The interaction token is required."));

        if (questions.Find(threadId) is { } pending)
        {
            if (pending.Token != reply.Token) throw Stale();
            string answer;
            if (pending.Question.Approval is { } approval)
            {
                var decision = Decision(approval.Request);
                // The existing planner and team-overlap handlers both accept the card's numeric reply codes.
                answer = ((int)decision).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                if (reply.Decision is not null || string.IsNullOrWhiteSpace(reply.Answer) || reply.Answer.Length > 4096)
                    throw new AppValidationException(Lang.T("Berikan jawaban teks hingga 4096 karakter tanpa keputusan izin.",
                        "Provide a text answer of up to 4096 characters without a permission decision."));
                answer = reply.Answer.Trim();
            }

            var all = reply.Decision == ApprovalDecision.AlwaysAll;
            if (all && (pending.AllConfirmation is null || pending.AllConfirmation != reply.Confirmation))
                throw new AppValidationException(ApprovalRequest.AllWarning);
            var prepared = await ResumeAsync(pending, answer, cancellationToken, allConfirmed: all) ?? throw Stale();
            _ = Task.Run(() => ExecuteAsync(prepared, NullThreadObserver.Instance, lifetime.ApplicationStopping), CancellationToken.None);
            if (pending.Question.Approval is not null) ApprovalAnswered(threadId, pending.ProjectId, threadId);
            return threadId;
        }

        if (publishApprovals.Find(threadId) is not { } publish || publish.Token != reply.Token) throw Stale();
        var publishDecision = Decision(publish.Request);
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            if (!await db.Threads.AnyAsync(t => t.Id == threadId && t.ProjectId == publish.ProjectId
                    && t.Status == ThreadStatus.Completed && t.RolledBackAt == null, cancellationToken))
                throw Stale();
        }
        if (!publishApprovals.TakeThread(publish)) throw Stale();
        var published = await PublishOnThreadAsync(publish, publishDecision, cancellationToken);
        ApprovalAnswered(threadId, publish.ProjectId, published);
        return published;

        ApprovalDecision Decision(ApprovalRequest request)
        {
            if (reply.Answer is not null || reply.Decision is not { } decision || !request.Offers(decision))
                throw new AppValidationException(Lang.T("Pilih salah satu keputusan izin yang tersedia tanpa jawaban teks.",
                    "Choose an available permission decision without a text answer."));
            return decision;
        }

        static OrchestrationException Stale() => new(Lang.T("Pertanyaan atau permintaan izin sudah berubah, dijawab, atau kedaluwarsa. Muat ulang thread.",
            "The question or permission request changed, was answered, or expired. Reload the thread."));
    }
}
