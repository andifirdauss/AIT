using AIThread.Common.DTOs;
using AIThread.Service.Databases;

namespace AIThread.Service.Interfaces;

// Local connection catalog and the subset each project may access. Backups remain scoped to the project that made them.
public interface IProjectDatabaseService
{
    Task<IReadOnlyList<ProjectDatabaseDto>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<ProjectDatabaseDto> CreateAsync(SaveProjectDatabaseRequest request, CancellationToken cancellationToken = default);

    Task<ProjectDatabaseDto> UpdateAsync(Guid id, SaveProjectDatabaseRequest request, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    Task<DatabaseTestResultDto> TestAsync(TestProjectDatabaseRequest request, CancellationToken cancellationToken = default);

    Task<ProjectDatabaseChoicesDto> GetChoicesAsync(Guid projectId, CancellationToken cancellationToken = default);

    Task SetSelectedAsync(Guid projectId, Guid databaseId, bool selected, CancellationToken cancellationToken = default);

    // Decrypted, for the tools of one thread. Empty when the project has none.
    Task<IReadOnlyList<DatabaseTarget>> GetTargetsAsync(Guid projectId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DatabaseBackupDto>> GetBackupsAsync(Guid projectId, CancellationToken cancellationToken = default);

    // Brings the table back to a backup; commits only when it then matches the backup exactly.
    Task<DatabaseRestoreResultDto> RestoreBackupAsync(Guid projectId, Guid backupId, CancellationToken cancellationToken = default);
}
