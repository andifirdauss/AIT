using AIThread.Common.Entities;
using AIThread.Common.Enums;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private async Task<string> RecoveryHintAsync(ThreadRun thread)
    {
        if (!RecoveryCheckpoint.Available(thread.PlanJson)) return string.Empty;
        await using var db = await dbFactory.CreateDbContextAsync();
        var done = await db.ThreadTasks.AsNoTracking()
            .Where(t => t.ThreadRunId == thread.Id && t.Order > 0 && t.Status == ThreadTaskStatus.Succeeded)
            .Select(t => t.TaskKey).ToListAsync();
        return RetryReply.Interruption(thread.Source, thread.SessionId, thread.PlanJson, done);
    }
}
