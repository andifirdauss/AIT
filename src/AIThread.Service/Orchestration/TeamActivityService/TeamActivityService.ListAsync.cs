using AIThread.Common.DTOs;
using AIThread.Service.Workspace;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class TeamActivityService
{
    public async Task<TeamOverviewDto?> ListAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await using var main = await factory.CreateDbContextAsync(cancellationToken);
        var key = await main.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.ProjectKey).SingleOrDefaultAsync(cancellationToken);
        if (key is null) return null;
        if (key.Length == 0) return new(false, []);
        await using var db = await store.CreateGitAsync(cancellationToken);
        return new(store.IsExternal && !ProjectKeyResolver.IsLocal(key), await ReadAsync(db, key, Guid.Empty, cancellationToken));
    }
}
