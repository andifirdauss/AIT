using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Service.Memory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    public async Task<IReadOnlyList<MemoryItemDto>> GetManyAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        var idList = ids.Distinct().Take(50).ToList();
        if (idList.Count == 0) return [];

        var results = new List<MemoryItemDto>();
        var projects = await LocalProjectsAsync(cancellationToken);
        var snapshots = new Dictionary<Guid, SmartMemoryReviews.Snapshot>();
        async Task<SmartMemoryReviews.Snapshot> Reviews(ProjectScope scope)
        {
            if (!snapshots.TryGetValue(scope.Id, out var snapshot))
                snapshots.Add(scope.Id, snapshot = await _reviews.ReadAsync(scope.Key, scope.Id, cancellationToken));
            return snapshot;
        }
        if (shortStore.IsConnected)
        {
            foreach (var id in idList)
            {
                try
                {
                    if (await shortStore.GetAsync(id) is { } record)
                    {
                        var scope = record.ProjectKey is { } key ? projects.FindByKey(key) : projects.Find(record.ProjectId);
                        // During promotion both copies can coexist. A reviewed ID must use the authoritative long copy.
                        if (scope is not null && (await Reviews(scope)).ContainsKey(id)) continue;
                        results.Add(ToDto(record, projects));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not read short memory {Id}", id);
                }
            }
        }

        var remaining = idList.Except(results.Select(r => r.Id)).ToList();
        if (remaining.Count == 0) return results;

        try
        {
            await using var db = await longStore.CreateAsync(cancellationToken);
            var longs = await db.LongMemories.AsNoTracking()
                .Where(m => remaining.Contains(m.Id))
                .ToListAsync(cancellationToken);

            remaining = remaining.Except(longs.Select(m => m.Id)).ToList();
            foreach (var group in longs.GroupBy(m => m.ProjectKey is { } key ? projects.FindByKey(key) : projects.Find(m.ProjectId)))
            {
                var reviews = group.Key is { } scope ? await Reviews(scope) : null;
                foreach (var row in group)
                    if (reviews?.IsRetired(row) != true) results.Add(ToDto(row, projects));
            }
            var read = results.Where(r => r.Level == MemoryLevel.Long).Select(r => r.Id).ToList();
            if (read.Count != 0)
                await db.LongMemories.Where(m => read.Contains(m.Id)).ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.HitCount, m => m.HitCount + 1)
                    .SetProperty(m => m.LastAccessedAt, DateTime.UtcNow), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LongStoreFailed(ex, "Could not read long memories");
        }
        if (remaining.Count > 0) results.AddRange(await BusinessPagesAsync(remaining, projects, cancellationToken));
        return results;
    }
}
