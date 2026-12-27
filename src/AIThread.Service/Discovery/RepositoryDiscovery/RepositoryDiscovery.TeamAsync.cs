using AIThread.Service.Workspace;
using AIThread.Data.Memory;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private async Task<bool> TeamAsync(Entry entry, CancellationToken ct)
    {
        if (!store.IsExternal || string.IsNullOrWhiteSpace(entry.Owner.Key) || ProjectKeyResolver.IsLocal(entry.Owner.Key))
        {
            entry.Team = [];
            return false;
        }
        try
        {
            entry.Team = await registry.ReadAsync(entry.Owner.Key, ct);
            return store.IsExternal;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is System.Data.Common.DbException || StoreErrors.IsUnreachable(ex)))
        {
            entry.Team = [];
            return false;
        }
    }
}
