using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Business;

public sealed partial class BusinessRuleService
{
    private async Task<string?> KeyAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Projects.AsNoTracking().Where(p => p.Id == projectId && p.ProjectKey != "")
            .Select(p => p.ProjectKey).SingleOrDefaultAsync(cancellationToken);
    }
}
