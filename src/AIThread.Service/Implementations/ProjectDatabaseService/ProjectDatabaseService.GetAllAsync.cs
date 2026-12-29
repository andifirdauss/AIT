using AIThread.Common.DTOs;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class ProjectDatabaseService
{
    public async Task<IReadOnlyList<ProjectDatabaseDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entities = await db.ProjectDatabases.AsNoTracking().OrderBy(d => d.Name).ToListAsync(cancellationToken);
        return entities.Select(ToDto).ToList();
    }
}
