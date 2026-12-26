using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryStorageService
{
    public async Task<MemoryStorageSettingsDto> GetAsync(CancellationToken cancellationToken = default)
    {
        var entity = await LoadAsync(cancellationToken);
        return new MemoryStorageSettingsDto(
            ToDto(entity.ShortMemoryStore),
            ToDto(entity.LongMemoryStore),
            new MemoryStoreStatusDto(shortStore.RemoteConnected, shortStore.Description, shortStore.Connection.Provider.ToString(), shortStore.HasReplica, shortStore.SyncConflicts,
                shortStore.LastSynchronizedAtUtc, shortStore.HasReplica ? "Local replica" : "Active store", shortStore.HasReplica ? shortStore.Description : null,
                shortStore.HasReplica ? "Local + server" : shortStore.Description, shortStore.ConflictDetails),
            new MemoryStoreStatusDto(await LongConnectedAsync(cancellationToken), longStore.Description, longStore.Connection.Provider.ToString(), longStore.HasReplica, longStore.SyncConflicts,
                longStore.LastSynchronizedAtUtc, longStore.HasReplica ? "Local replica" : "Active store", longStore.HasReplica ? longStore.Description : null,
                longStore.HasReplica ? "Local + server" : longStore.Description, longStore.ConflictDetails),
            ToDto(entity.BusinessMemoryStore),
            new MemoryStoreStatusDto(await BusinessConnectedAsync(cancellationToken), businessStore.Description, businessStore.Connection.Provider.ToString(), false, 0, null, "Active store", null, businessStore.Description, []));
    }
}
