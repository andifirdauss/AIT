using AIThread.Common.Enums;

namespace AIThread.Common.DTOs;

// Saved connection of one memory level. The password itself never leaves the server.
public record MemoryStoreDto(
    MemoryStoreProvider Provider,
    string? Host,
    int? Port,
    string? Database,
    string? Username,
    bool HasPassword,
    string? Options);

// Connected describes the configured endpoint, not the availability of its local replica.
public record MemoryStoreStatusDto(
    bool Connected,
    string Description,
    string? SourceProvider = null,
    bool LocalReplica = false,
    int SyncConflicts = 0,
    DateTime? LastSynchronizedAtUtc = null,
    string? LocalLabel = null,
    string? ServerLabel = null,
    string? MergedLabel = null,
    IReadOnlyList<string>? ConflictDetails = null);

// BusinessMemory is where the business wiki is kept (relational stores only).
public record MemoryStorageSettingsDto(
    MemoryStoreDto ShortMemory,
    MemoryStoreDto LongMemory,
    MemoryStoreStatusDto ShortStatus,
    MemoryStoreStatusDto LongStatus,
    MemoryStoreDto BusinessMemory,
    MemoryStoreStatusDto BusinessStatus);

// Password empty and ClearPassword false = keep the stored password.
public record SaveMemoryStoreRequest(
    MemoryStoreProvider Provider,
    string? Host,
    int? Port,
    string? Database,
    string? Username,
    string? Password,
    bool ClearPassword,
    string? Options);

// CopyExistingData copies the memories of a store being replaced into the new one; the old store is left untouched.
// BusinessMemory null keeps the business memory store as it is (clients that predate it).
public record UpdateMemoryStorageRequest(
    SaveMemoryStoreRequest ShortMemory,
    SaveMemoryStoreRequest LongMemory,
    bool CopyExistingData = true,
    SaveMemoryStoreRequest? BusinessMemory = null);

public record MemoryStorageUpdateResultDto(
    MemoryStorageSettingsDto Settings,
    int CopiedShort,
    int CopiedLong,
    IReadOnlyList<string> Warnings,
    int CopiedBusiness = 0);

public record TestMemoryStoreRequest(MemoryLevel Level, SaveMemoryStoreRequest Store);

public record MemoryStoreTestResultDto(bool Success, long LatencyMs, string Message);

// Empty side = deletion. Colliding catalog keys may have different row ids on the two sides.
public record MemoryConflictRowDto(Guid Id, string Label, string? Description, IReadOnlyDictionary<string, string> Fields);
public record MemoryConflictDto(string Entity, string Version, IReadOnlyList<MemoryConflictRowDto> Local,
    IReadOnlyList<MemoryConflictRowDto> Server, bool CanMerge, int? MaxDescriptionLength = null);

public enum MemoryConflictChoice { Local = 1, Server, Merge }
public record ResolveMemoryConflictRequest(string Version, MemoryConflictChoice Choice, string? Description = null);
