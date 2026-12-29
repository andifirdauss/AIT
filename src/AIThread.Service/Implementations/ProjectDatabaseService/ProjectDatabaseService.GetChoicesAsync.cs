using AIThread.Common.DTOs;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class ProjectDatabaseService
{
    public async Task<ProjectDatabaseChoicesDto> GetChoicesAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var catalog = await db.ProjectDatabases.OrderBy(d => d.Name)
            .Select(d => new DatabaseChoiceDto(d.Id, d.Name, d.Provider, d.Environment, d.AllowWrites)).ToListAsync(cancellationToken);
        var selected = await db.ProjectDatabaseLinks.Where(link => link.ProjectId == projectId)
            .Select(link => link.DatabaseId).ToListAsync(cancellationToken);
        return new ProjectDatabaseChoicesDto(catalog, selected);
    }
}
