using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class ScanQueue
{
    private async Task<Target?> GetTargetAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await using var db = await projects.CreateDbContextAsync(cancellationToken);
        return await db.Projects.Where(p => p.Id == projectId)
            .Select(p => new Target(p.RootPath, p.ProjectKey)).SingleOrDefaultAsync(cancellationToken);
    }
}
