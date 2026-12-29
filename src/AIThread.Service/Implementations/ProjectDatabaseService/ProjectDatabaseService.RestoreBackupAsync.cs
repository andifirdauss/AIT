using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Databases;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class ProjectDatabaseService
{
    public async Task<DatabaseRestoreResultDto> RestoreBackupAsync(Guid projectId, Guid backupId, CancellationToken cancellationToken = default)
    {
        var (record, snapshot) = await LoadBackupAsync(projectId, backupId, cancellationToken);
        var target = (await GetTargetsAsync(projectId, cancellationToken)).FirstOrDefault(t => t.Id == record.ProjectDatabaseId)
                     ?? throw new AppValidationException(Lang.T("Pilih kembali koneksi database ini untuk memulihkan backup.", "Select this database connection again to restore its backup."));
        if (!target.AllowWrites)
            throw new AppValidationException(Lang.T("Aktifkan akses tulis koneksi ini untuk memulihkan backup.", "Enable writes on this connection to restore its backup."));
        try
        {
            var counts = await queries.RestoreAsync(target, snapshot, cancellationToken);
            var who = (await settingService.GetRuntimeAsync(cancellationToken)).EffectiveDeveloperName;
            await backups.MarkRestoredAsync(backupId, who, cancellationToken);
            var message = Lang.T($"Tabel {record.Table} di {target.Name} dipulihkan ke backup {record.CreatedAt:yyyy-MM-dd HH:mm} UTC: {counts.Updated} diubah kembali, {counts.Inserted} disisipkan lagi, {counts.Deleted} dihapus.",
                $"Table {record.Table} on {target.Name} restored to the backup of {record.CreatedAt:yyyy-MM-dd HH:mm} UTC: {counts.Updated} changed back, {counts.Inserted} inserted again, {counts.Deleted} deleted.");
            activityLog.Success("database", message, record.ThreadRunId, projectId);
            return new DatabaseRestoreResultDto(true, counts.Updated, counts.Inserted, counts.Deleted, message);
        }
        catch (DatabaseToolException)
        {
            var message = Lang.T($"Pemulihan {record.Table} di {target.Name} gagal. Tidak ada data yang diubah.", $"Restoring {record.Table} on {target.Name} failed. No data was changed.");
            activityLog.Error("database", message, record.ThreadRunId, projectId);
            return new DatabaseRestoreResultDto(false, 0, 0, 0, message);
        }
    }
}
