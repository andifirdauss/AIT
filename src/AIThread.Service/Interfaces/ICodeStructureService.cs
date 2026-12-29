using AIThread.Common.DTOs;
using AIThread.Service.Workspace.Structure;

namespace AIThread.Service.Interfaces;

// Folder and class tree of a project for Project > Detail. The project is walked on first use and again when the last
// walk is older than a minute (or on rescan); unchanged files keep their outline.
public interface ICodeStructureService
{
    Task<CodeStructureSummaryDto> GetSummaryAsync(Guid projectId, bool rescan, CancellationToken cancellationToken = default);

    // path: a folder relative to the root; empty for the root.
    Task<StructureFolderDto> GetFolderAsync(Guid projectId, string? path, CancellationToken cancellationToken = default);

    Task<StructureFileDto> GetFileAsync(Guid projectId, string path, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StructureGroupDto>> GetGroupsAsync(Guid projectId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StructureTypeSummaryDto>> GetTypesAsync(Guid projectId, string group, CancellationToken cancellationToken = default);

    Task<StructureClassDto> GetClassAsync(Guid projectId, string group, string name, string? container, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StructureSearchHitDto>> SearchAsync(Guid projectId, string query, CancellationToken cancellationToken = default);

    // What one function calls (key from a member of /structure/file or /structure/class); null when it was never read.
    Task<StructureFunctionCallsDto?> GetCallsAsync(Guid projectId, string key, CancellationToken cancellationToken = default);

    // For the function call scanner: the project's current snapshot, walked first when there is none or it is stale.
    Task<StructureSnapshot> GetSnapshotAsync(Guid projectId, CancellationToken cancellationToken);

    // Read-only hint: never schedules a scan. A consumer must check the file content before reusing an outline.
    StructureSnapshot? CurrentSnapshot(Guid projectId);

    // After a thread or a rollback changed files: walks the project again in the background, so the tree is current
    // when it is opened. Never blocks or fails the caller; requests made while one is waiting share it.
    void Refresh(Guid projectId);
}
