using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Git;

public sealed partial class DeploymentService
{
    private async Task<(string Key, string Root)?> ProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var project = await db.Projects.AsNoTracking().Where(p => p.Id == projectId)
            .Select(p => new { p.ProjectKey, p.RootPath }).FirstOrDefaultAsync(cancellationToken);
        return project?.ProjectKey is { Length: > 0 } key ? (key, project.RootPath) : null;
    }
}
