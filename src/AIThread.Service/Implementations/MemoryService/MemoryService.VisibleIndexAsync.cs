using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using Microsoft.EntityFrameworkCore;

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
        if (shorts.Count > 0)
            foreach (var entry in longs) shorts.Remove(entry.Id);
        if (scope is not null && longs.Count != 0)
        {
            var retired = await RetiredAsync(scope, cancellationToken);
            if (retired.Count != 0) longs = longs.Where(e => !retired.Contains(e.Id)).ToList();
        }
        IReadOnlyList<MemoryIndexEntry> entries = shorts.Count == 0 ? longs : [.. shorts.Values.Select(ToIndexEntry), .. longs];

        // A rollback must remain effective locally even when its external store was offline at the time.
        var sources = entries.Where(e => e.Kind == MemoryKind.Lesson && e.SourceThreadId.HasValue)
            .Select(e => e.SourceThreadId!.Value).Distinct().ToList();
        if (sources.Count == 0) return entries;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var withdrawn = await db.Threads.AsNoTracking().Where(t => sources.Contains(t.Id) && (t.RolledBackAt != null || t.Status != ThreadStatus.Completed))
            .Select(t => t.Id).ToHashSetAsync(cancellationToken);
        return withdrawn.Count == 0 ? entries : entries.Where(e => e.Kind != MemoryKind.Lesson || !withdrawn.Contains(e.SourceThreadId.GetValueOrDefault())).ToList();
    }
}
