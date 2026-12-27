using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    // Keep the index label-only. Verify descriptions only for the IDs the user explicitly excluded.
    private async Task<HashSet<Guid>> RetiredAsync(ProjectScope scope, CancellationToken cancellationToken)
    {
        var reviews = await _reviews.ReadAsync(scope.Key, scope.Id, cancellationToken);
        var ids = reviews.Where(r => r.Value.Retired).Select(r => r.Key).ToHashSet();
        if (ids.Count == 0) return ids;
        try
        {
            await using var db = await longStore.CreateAsync(cancellationToken);
            var rows = await WhereVisible(db.LongMemories.AsNoTracking(), scope, includeKnowledge: false)
                .Where(m => ids.Contains(m.Id)).ToListAsync(cancellationToken);
            return rows.Where(reviews.IsRetired).Select(m => m.Id).ToHashSet();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LongStoreFailed(ex, "Could not verify excluded memory");
            return ids;
        }
    }
}
