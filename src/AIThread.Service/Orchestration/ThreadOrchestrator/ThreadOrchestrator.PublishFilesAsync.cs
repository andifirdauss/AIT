using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Models;
using AIThread.Service.Workspace;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // Plan-less publish uses the latest owner of each path written by recent threads in this chat.
    private async Task<(IReadOnlyList<string> Files, IReadOnlyList<Guid> SourceThreadIds)> PublishFilesAsync(
        ThreadRun thread, ProjectContext project, bool sessionWide, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        List<Guid> ids = [thread.Id];
        if (sessionWide && !string.IsNullOrEmpty(thread.SessionId))
        {
            ids = await db.Threads.AsNoTracking()
                .Where(t => t.SessionId == thread.SessionId && t.ProjectId == project.ProjectId && t.RolledBackAt == null
                            && (t.Status == ThreadStatus.Completed || t.Status == ThreadStatus.Failed))
                .OrderByDescending(t => t.CreatedAt)
                .Take(SessionChanges.MaxThreads)
                .Select(t => t.Id)
                .ToListAsync(cancellationToken);
        }

        var snapshots = await db.ThreadFileSnapshots.AsNoTracking()
            .Where(s => ids.Contains(s.ThreadRunId) && (s.AfterHash != null || s.Removed))
            .OrderByDescending(s => s.UpdatedAt ?? s.CreatedAt).ThenByDescending(s => s.CreatedAt).ThenBy(s => s.Id)
            .Select(s => new { s.FilePath, s.ThreadRunId })
            .ToListAsync(cancellationToken);
        var scope = new WorkspaceScope(project.RootPath);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<Guid>();
        foreach (var snapshot in snapshots)
            if (paths.Add(scope.FromStored(snapshot.FilePath))) sources.Add(snapshot.ThreadRunId);
        return (paths.ToList(), sources.ToList());
    }
}
