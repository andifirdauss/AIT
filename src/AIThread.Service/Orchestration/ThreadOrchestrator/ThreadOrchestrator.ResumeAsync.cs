using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Approvals;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // Chat and native replies have already taken the question. A thread-page reply must claim that exact
    // question after the cancellable reads, before logging anything or starting work.
    private async Task<PreparedThread?> ResumeAsync(PendingQuestion pending, string answer, CancellationToken cancellationToken,
        ThreadRequest? chat = null, bool allConfirmed = false)
    {
        if (pending.Question.Approval is not null && ApprovalReply.Parse(answer) == ApprovalDecision.AlwaysAll && !allConfirmed)
            throw new AppValidationException(ApprovalRequest.AllWarning);
        ThreadRun? thread;
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
            thread = await db.Threads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == pending.ThreadId, cancellationToken);
        if (thread is not { Status: ThreadStatus.AwaitingInput } || thread.ProjectId != pending.ProjectId ||
            chat is not null && (chat.Source != thread.Source || chat.SessionId != thread.SessionId)) return null;

        var project = await projectService.GetContextAsync(pending.ProjectId, cancellationToken);
        if (project is null) return null;

        var request = chat ?? Redacted(new ThreadRequest(thread.Source, answer, null, null, thread.WorkingDirectory,
            pending.ProjectId, thread.SessionId, pending.Conversation.Session)
        {
            InteractiveWorkspace = pending.Conversation.InteractiveWorkspace
        });
        if (chat is null && !questions.TryTake(pending)) return null;

        if (pending.Question.Approval?.Team is not null)
            return new PreparedThread(thread, project, request with { Prompt = thread.Prompt }, pending, request.Prompt);

        // Wrapper, reviewer and context keeper see the original request together with the clarification.
        var clarified = request with
        {
            Prompt = $"{thread.Prompt}\n\n---\nAIT asked:{pending.Question.Question}\nDeveloper answered: {request.Prompt}"
        };
        activityLog.Info("thread", Lang.T($"Jawaban untuk pertanyaan planner diterima: {Truncate(request.Prompt.ReplaceLineEndings(" "), 160)}", $"Answer to the planner's question received: {Truncate(request.Prompt.ReplaceLineEndings(" "), 160)}"), thread.Id, thread.ProjectId);
        return new PreparedThread(thread, project, clarified, pending, request.Prompt);
    }
}
