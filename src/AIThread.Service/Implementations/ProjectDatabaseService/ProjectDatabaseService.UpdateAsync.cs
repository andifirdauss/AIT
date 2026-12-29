using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class ProjectDatabaseService
{
    public async Task<ProjectDatabaseDto> UpdateAsync(Guid id, SaveProjectDatabaseRequest request, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.ProjectDatabases.SingleOrDefaultAsync(d => d.Id == id, cancellationToken)
                     ?? throw new AppValidationException(Lang.T("Database tidak ditemukan.", "Database not found."));
        var destination = ToConnection(entity, null);
        Apply(entity, request);
        var name = entity.Name.ToUpperInvariant();
        if (await db.ProjectDatabases.AnyAsync(d => d.Name.ToUpper() == name && d.Id != id, cancellationToken))
            throw new AppValidationException(Lang.T($"Database bernama '{entity.Name}' sudah ada.", $"A database named '{entity.Name}' already exists."));
        if (destination != ToConnection(entity, null) &&
            (await db.ProjectDatabaseLinks.AnyAsync(link => link.DatabaseId == id, cancellationToken) ||
             await db.DatabaseBackups.AnyAsync(b => b.ProjectDatabaseId == id, cancellationToken)))
            throw new AppValidationException(Lang.T("Koneksi ini dipakai proyek atau punya backup. Tambahkan koneksi baru untuk tujuan yang berbeda.",
                "This connection is selected by a project or has backups. Add a new connection for a different destination."));
        if (destination != ToConnection(entity, null) && request.Password is null && entity.PasswordProtected is not null)
            throw new AppValidationException(Lang.T("Isi ulang password jika pengaturan koneksi berubah.", "Re-enter the password when changing connection settings."));

        entity.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }
}
