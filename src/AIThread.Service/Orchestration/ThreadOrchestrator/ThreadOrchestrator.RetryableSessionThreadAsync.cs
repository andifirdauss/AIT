using AIThread.Common.Enums;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // The chat's last thread when it belongs to this project, has finished, and still has planned tasks that did not
    // succeed; null otherwise, and the reply then reaches the planner as a normal prompt.
    private async Task<Guid?> RetryableSessionThreadAsync(ThreadRequest request, CancellationToken cancellationToken)
    {
        var anchor = request.Session?.ThreadIds.LastOrDefault() ?? Guid.Empty;
        if (anchor == Guid.Empty && string.IsNullOrWhiteSpace(request.SessionId)) return null;

        // A crash may have prevented the CLI from receiving an anchor. Only the latest matching session can
        // stand in for it; never guess by folder, or accept an anchor pasted from another chat.
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var thread = await db.Threads.AsNoTracking()
            .Where(t => t.ProjectId == request.ProjectId && t.Source == request.Source && t.SessionId == request.SessionId
                && (anchor == Guid.Empty || t.Id == anchor))
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new { t.Id, t.SessionId, t.Status, t.PlanJson, t.RolledBackAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (thread is null || thread.SessionId != request.SessionId || thread.RolledBackAt is not null ||
            thread.Status is not (ThreadStatus.Completed or ThreadStatus.Failed or ThreadStatus.Cancelled)) return null;
        var threadId = thread.Id;
        if (string.IsNullOrWhiteSpace(thread.PlanJson) || !ThreadPlan.TryParse(thread.PlanJson, out var plan, out _) || plan is null) return null;

        var succeeded = await db.ThreadTasks.AsNoTracking()
            .Where(t => t.ThreadRunId == threadId && t.Status == ThreadTaskStatus.Succeeded)
            .Select(t => t.TaskKey)
            .ToListAsync(cancellationToken);
        return plan.Tasks.Any(t => t is not null && !succeeded.Contains(t.Id, StringComparer.OrdinalIgnoreCase)) ? threadId : null;
    }
}
