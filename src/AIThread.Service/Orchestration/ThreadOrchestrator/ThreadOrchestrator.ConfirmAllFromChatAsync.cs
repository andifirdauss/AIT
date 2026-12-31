using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Approvals;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // A bare 5 (or "all") is never a grant. Only the exact, current second reply authorizes the original action.
    private async Task<ThreadResult?> ConfirmAllFromChatAsync(ThreadRequest request, IThreadObserver observer, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.SessionId)) return null;
        var text = request.Prompt.Trim();
        var confirming = text.StartsWith("confirm all ", StringComparison.OrdinalIgnoreCase) ||
                         text.StartsWith("konfirmasi semua ", StringComparison.OrdinalIgnoreCase);
        if (!confirming && ApprovalReply.Parse(text) != ApprovalDecision.AlwaysAll) return null;
        var pending = questions.FindSession(request.SessionId, request.ProjectId);
        if (pending?.Question.Approval is null) return null;
        var progress = new ClientProgress(observer, false);
        var id = pending.ThreadId;
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var thread = await db.Threads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.ProjectId == request.ProjectId &&
            t.Source == request.Source && t.SessionId == request.SessionId && t.Status == ThreadStatus.AwaitingInput, token);
        if (thread is null) throw new AppValidationException(Lang.T("Izin tidak lagi tersedia.", "Permission no longer available."));
        if (confirming && pending.AllConfirmation is { } code && pending.Question.Approval.Request.AllowAll &&
            request.Images is not { Count: > 0 } && request.ReplyFiles is null &&
            (text.Equals($"confirm all {code}", StringComparison.OrdinalIgnoreCase) || text.Equals($"konfirmasi semua {code}", StringComparison.OrdinalIgnoreCase)))
        {
            if (!questions.TryTake(pending)) throw new AppValidationException(Lang.T("Izin kedaluwarsa.", "Permission expired."));
            var resume = await ResumeAsync(pending, "5", token, request with { Prompt = "5", PromptContext = null, ConversationContext = null }, allConfirmed: true);
            if (resume is null) throw new AppValidationException(Lang.T("Izin kedaluwarsa.", "Permission expired."));
            return await ExecuteAsync(resume, observer, token);
        }
        var message = Lang.T("Izin belum diberikan. Pilih opsi yang tersedia pada permintaan terakhir.",
            "Permission not granted. Choose an available option from the latest request.");
        if (!confirming && questions.BeginAllConfirmation(pending) is { } challenge)
            message = ApprovalRequest.AllWarning + Lang.T($"\nBalas `konfirmasi semua {challenge}` untuk menyetujui atau `3` untuk menolak.",
                $"\nReply `confirm all {challenge}` to approve or `3` to deny.");
        if (request.Source == ThreadSource.Telegram)
            await db.Threads.Where(t => t.Id == id && t.Status == ThreadStatus.AwaitingInput)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.FinalResponse, message), token);
        await progress.FinalAsync(message, token);
        return new ThreadResult(id, ThreadStatus.AwaitingInput, progress.Transcript, 0);
    }
}
