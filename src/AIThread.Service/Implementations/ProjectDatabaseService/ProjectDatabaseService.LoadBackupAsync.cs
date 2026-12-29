using AIThread.Common.Localization;
using AIThread.Service.Databases;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class ProjectDatabaseService
{
    private async Task<(Common.Entities.DatabaseBackup Record, BackupSnapshot Snapshot)> LoadBackupAsync(Guid projectId, Guid backupId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        if (!await db.DatabaseBackups.AnyAsync(b => b.Id == backupId && b.ProjectId == projectId, cancellationToken))
            throw new AppValidationException(Lang.T("Backup proyek tidak ditemukan.", "Project backup not found."));
        try
        {
            return await backups.LoadAsync(backupId, cancellationToken);
        }
        catch (DatabaseToolException)
        {
            throw new AppValidationException(Lang.T("Backup tidak bisa dibaca.", "The backup cannot be read."));
        }
    }
}
