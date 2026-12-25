using AIThread.Common.DTOs;
using AIThread.Common.Enums;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    private async Task<IReadOnlyList<MemoryIndexEntry>> VisibleIndexAsync(ProjectScope? scope, CancellationToken cancellationToken)
    {
        // Read short first: promotion inserts long before deleting short. A concurrent read can see both copies.
        var shorts = (await SafeShortAsync())
            .Where(r => r.Type == MemoryType.Knowledge || (scope is not null && scope.Owns(r.ProjectKey, r.ProjectId)))
            .ToDictionary(r => r.Id);
        var longs = await LongIndexAsync(scope, cancellationToken);
        if (shorts.Count == 0) return longs;

        // Keep the promoted metadata without building a second index over the entire long store.
        foreach (var entry in longs) shorts.Remove(entry.Id);
        if (shorts.Count == 0) return longs;
        var entries = new List<MemoryIndexEntry>(shorts.Count + longs.Count);
        foreach (var record in shorts.Values) entries.Add(ToIndexEntry(record));
        entries.AddRange(longs);
        return entries;
    }
}
