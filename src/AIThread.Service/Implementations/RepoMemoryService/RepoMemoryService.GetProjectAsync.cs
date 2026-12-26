using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private async Task<RepoProject?> GetProjectAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await projects.CreateDbContextAsync(cancellationToken);
        return await db.Projects.AsNoTracking().Where(p => p.Id == id)
            .Select(p => new RepoProject(p.Id, p.Name, p.RootPath, p.ProjectKey, p.ProjectKeySource)).SingleOrDefaultAsync(cancellationToken);
    }
}
