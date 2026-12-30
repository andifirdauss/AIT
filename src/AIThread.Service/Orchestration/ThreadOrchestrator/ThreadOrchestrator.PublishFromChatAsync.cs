using AIThread.Common.Enums;
using AIThread.Service.Approvals;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // "1", "2" or "3" in the chat right after a thread asked to commit/push.
    private async Task<ThreadResult> PublishFromChatAsync(PendingPublish pending, ApprovalDecision decision, IThreadObserver observer, CancellationToken cancellationToken)
    {
        var progress = new ClientProgress(observer, false);
        if (await projectService.GetContextAsync(pending.ProjectId, cancellationToken) is { } project)
            await progress.AnchorAsync(project.Name, pending.ThreadId, cancellationToken);
        await progress.FinalAsync(await AnswerPublishAsync(pending, decision, cancellationToken), cancellationToken);
        return new ThreadResult(pending.ThreadId, ThreadStatus.Completed, progress.Transcript, 0);
    }
}
