using System.Globalization;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Approvals;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    public async Task<ThreadResult?> RunNativeAnswerAsync(ThreadRequest request, NativeChoiceClient client, string toolUseId,
        NativeChoiceAnswer answer, IThreadObserver observer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Source != ThreadSource.ClaudeCode || string.IsNullOrWhiteSpace(request.SessionId)) return null;
        var session = request.SessionId;
        var canApprove = request.NativeApprovals && request.NativeChoiceClient == client;
        var pending = questions.FindNative(session, request.ProjectId, client, toolUseId);
        if (pending is null)
        {
            if (!canApprove || publishApprovals.FindNative(session, request.ProjectId, client, toolUseId) is not { } publish ||
                !publish.NativeChoice!.TryDecision(publish.Request, answer, out var selected) || selected is not { } publication) return null;
            using var lang = Lang.Use(publish.NativeChoice.Language);
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            if (!await db.Threads.AnyAsync(t => t.Id == publish.ThreadId && t.Source == request.Source && t.ProjectId == request.ProjectId &&
                t.SessionId == session && t.Status == ThreadStatus.Completed && t.RolledBackAt == null, cancellationToken) ||
                !publishApprovals.TakeThread(publish)) return null;
            var result = await PublishFromChatAsync(publish, publication, observer, cancellationToken);
            ApprovalAnswered(publish.ThreadId, publish.ProjectId, result.ThreadId);
            return result;
        }

        var picker = pending.NativeChoice!;
        using var language = Lang.Use(picker.Language);
        string response;
        var allConfirmed = false;
        if (pending.Question.Approval is { } approval)
        {
            if (!canApprove || !picker.TryDecision(approval.Request, answer, out var selected)) return null;
            if (selected is null)
            {
                // Advanced is navigation, never consent. Keep the same expiry but invalidate the old tool and card.
                var next = NativeApproval.Create(approval.Request, client, picker.Project!, MaskApproval, advanced: true);
                if (next is null || !questions.Replace(pending, pending with
                    { NativeChoice = next, Token = Guid.NewGuid().ToString("N"), AllConfirmation = null })) return null;
                if (observer is ILiveProgressObserver live) live.Bind(pending.ThreadId);
                return new ThreadResult(pending.ThreadId, ThreadStatus.AwaitingInput, string.Empty, 0) { NativeChoice = next };
            }
            if (!questions.TryTake(pending)) return null;
            allConfirmed = selected == ApprovalDecision.AlwaysAll;
            response = ((int)selected.Value).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            if (questions.TryTakeNative(session, request.ProjectId, client, toolUseId, answer) is null) return null;
            response = answer.Option?.ToString(CultureInfo.InvariantCulture) ?? answer.Text!.Trim();
        }

        PreparedThread? prepared = null;
        try
        {
            var reply = Redacted(request with { Prompt = response, NativeChoiceClient = request.NativeChoiceClient == client ? client : null });
            if (await ResumeAsync(pending, reply.Prompt, cancellationToken, reply, allConfirmed) is { } resumed)
            {
                prepared = resumed;
                if (pending.Question.Approval is null)
                    prepared = resumed with { PlannerAnswer = answer.Option is not null
                        ? pending.Question.AnswerFor(reply.Prompt) : PlannerQuestion.FreeTextAnswer(reply.Prompt) };
                else ApprovalAnswered(pending.ThreadId, pending.ProjectId, pending.ThreadId);
            }
        }
        finally
        {
            if (prepared is null)
                await UnansweredQuestions.CloseAsync(dbFactory, eventBus, [pending.ThreadId],
                    Lang.T("Pertanyaan AIT tidak dapat dilanjutkan.", "The AIT question could not be resumed."));
        }
        return prepared is null ? null : await ExecuteAsync(prepared, observer, cancellationToken);
    }
}
