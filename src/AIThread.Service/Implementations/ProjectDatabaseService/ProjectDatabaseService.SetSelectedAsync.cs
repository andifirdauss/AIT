using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class ProjectDatabaseService
{
    public async Task SetSelectedAsync(Guid projectId, Guid databaseId, bool selected, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var link = await db.ProjectDatabaseLinks.FindAsync([projectId, databaseId], cancellationToken);
        if (selected)
        {
            if (link is not null) return;
            if (!await db.Projects.AnyAsync(p => p.Id == projectId, cancellationToken))
                throw new AppValidationException(Lang.T("Proyek tidak ditemukan.", "Project not found."));
            if (!await db.ProjectDatabases.AnyAsync(d => d.Id == databaseId, cancellationToken))
                throw new AppValidationException(Lang.T("Database tidak ditemukan.", "Database not found."));
            db.ProjectDatabaseLinks.Add(new ProjectDatabaseLink { ProjectId = projectId, DatabaseId = databaseId });
        }
        else
        {
            if (link is null) return;
            db.ProjectDatabaseLinks.Remove(link);
            var target = databaseId.ToString();
            var grants = await db.ApprovalGrants.Where(g => g.ProjectId == projectId && g.Kind == ApprovalKind.DatabaseWrite && g.Target == target)
                .ToListAsync(cancellationToken);
            db.ApprovalGrants.RemoveRange(grants);
        }
        await db.SaveChangesAsync(cancellationToken);
    }
}
