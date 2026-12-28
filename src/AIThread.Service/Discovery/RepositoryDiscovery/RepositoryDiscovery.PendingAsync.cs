using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    public async Task<Guid[]> PendingAsync(CancellationToken ct)
    {
        if (!File.Exists(Path.Combine(_dir, "links.json"))) return [];
        var state = await LoadAsync(ct);
        var ids = new List<Guid>();
        foreach (var entry in state.Entries.Values)
        {
            if (entry.Profile is null || entry.SnoozeUntil > DateTime.UtcNow) continue;
            if (entry.Preferences.UseTeam && store.IsExternal) await TeamAsync(entry, ct);
            if (Hints(entry).Any(h => !entry.Choices.Any(c => Eq.Equals(c.Hint.Name, h.Name))) ||
                entry.Choices.Any(c => c.Status == "linked" && (Target(state, c) is not { } target || !Directory.Exists(target.Owner.Root))))
                ids.Add(entry.Owner.Id);
        }
        return ids.ToArray();
    }
}
