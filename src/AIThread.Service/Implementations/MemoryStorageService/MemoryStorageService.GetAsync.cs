using AIThread.Common.DTOs;
using AIThread.Common.Localization;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryStorageService
{
    public async Task<MemoryStorageSettingsDto> GetAsync(CancellationToken cancellationToken = default)
    {
        var entity = await LoadAsync(cancellationToken);
        var local = Lang.T("Salinan lokal", "Local replica");
        var active = Lang.T("Penyimpanan aktif", "Active store");
        var merged = Lang.T("Lokal + server", "Local + server");
        return new MemoryStorageSettingsDto(
            ToDto(entity.ShortMemoryStore),
            ToDto(entity.LongMemoryStore),
            new MemoryStoreStatusDto(shortStore.RemoteConnected, shortStore.Description, shortStore.Connection.Provider.ToString(), shortStore.HasReplica, shortStore.SyncConflicts,
                shortStore.LastSynchronizedAtUtc, shortStore.HasReplica ? local : active, shortStore.HasReplica ? shortStore.Description : null,
                shortStore.HasReplica ? merged : shortStore.Description, shortStore.ConflictDetails),
            new MemoryStoreStatusDto(await LongConnectedAsync(cancellationToken), longStore.Description, longStore.Connection.Provider.ToString(), longStore.HasReplica, longStore.SyncConflicts,
                longStore.LastSynchronizedAtUtc, longStore.HasReplica ? local : active, longStore.HasReplica ? longStore.Description : null,
                longStore.HasReplica ? merged : longStore.Description, longStore.ConflictDetails),
            ToDto(entity.BusinessMemoryStore),
            new MemoryStoreStatusDto(await BusinessConnectedAsync(cancellationToken), businessStore.Description, businessStore.Connection.Provider.ToString(), false, 0, null, active, null, businessStore.Description, []));
    }
}
