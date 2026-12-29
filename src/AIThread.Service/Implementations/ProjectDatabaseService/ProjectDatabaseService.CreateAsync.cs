using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class ProjectDatabaseService
{
    public async Task<ProjectDatabaseDto> CreateAsync(SaveProjectDatabaseRequest request, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = new ProjectDatabase();
        Apply(entity, request);
        var name = entity.Name.ToUpperInvariant();
        if (await db.ProjectDatabases.AnyAsync(d => d.Name.ToUpper() == name, cancellationToken))
            throw new AppValidationException(Lang.T($"Database bernama '{entity.Name}' sudah ada.", $"A database named '{entity.Name}' already exists."));

        db.ProjectDatabases.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        activityLog.Info("database", Lang.T($"Koneksi database ditambahkan: {entity.Name}.", $"Database connection added: {entity.Name}."));
        return ToDto(entity);
    }
}
