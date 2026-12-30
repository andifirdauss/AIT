using AIThread.Common.Enums;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // The latest earlier AIT thread of this chat (not the running one), with the files its succeeded tasks left behind
    // followed by the files its planner read, and what that planner went through.
    private async Task<SessionThread?> LastSessionThreadAsync(ThreadRequest request, Guid currentThreadId, CancellationToken cancellationToken)
    {
        var threadId = request.Session?.ThreadIds.LastOrDefault(id => id != currentThreadId) ?? Guid.Empty;
        if (threadId == Guid.Empty || string.IsNullOrEmpty(request.SessionId)) return null;

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var thread = await db.Threads.AsNoTracking().Where(t => t.Id == threadId && t.ProjectId == request.ProjectId
                && t.Source == request.Source && t.SessionId == request.SessionId)
            .Select(t => new { t.Prompt, t.InvestigationJson, t.SessionId, t.Status, t.RolledBackAt, t.BenchmarkJson }).FirstOrDefaultAsync(cancellationToken);
        if (thread is null || !string.Equals(thread.SessionId, request.SessionId, StringComparison.Ordinal)) return null;

        var tasks = await db.ThreadTasks.AsNoTracking()
            .Where(t => t.ThreadRunId == threadId && t.Status == ThreadTaskStatus.Succeeded)
            .OrderBy(t => t.Order)
            .Select(t => new { t.FilePath, t.TargetPath, t.Title })
            .ToListAsync(cancellationToken);
        var investigation = InvestigationLog.FromJson(thread.InvestigationJson);
        var edited = tasks.Select(t => string.IsNullOrWhiteSpace(t.TargetPath) ? t.FilePath : t.TargetPath)
            .Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var files = edited.Concat(investigation?.FilePaths() ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var documentation = thread.Status == ThreadStatus.Completed && thread.RolledBackAt is null &&
            (DocumentationEdit.IsRequested(thread.Prompt) || DocumentationEdit.IsFollowUp(thread.Prompt)
                && ThreadBenchmark.Read(thread.BenchmarkJson)?.Workflow?.Path == "direct" && tasks.All(t => t.Title == "Edit comments and regions"))
            ? edited : [];
        return new SessionThread(threadId, thread.Prompt, files, investigation is { IsEmpty: false }, documentation);
    }
}
