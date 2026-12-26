using AIThread.Common.DTOs;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    public async Task<IReadOnlyList<RepoMemoryStatusDto>> StatusesAsync(CancellationToken cancellationToken)
    {
        await using var db = await projects.CreateDbContextAsync(cancellationToken);
        var candidates = await db.Projects.AsNoTracking().OrderBy(p => p.Name)
            .Select(p => new RepoProject(p.Id, p.Name, p.RootPath, p.ProjectKey, p.ProjectKeySource)).ToListAsync(cancellationToken);
        var statuses = new RepoMemoryStatusDto?[candidates.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, candidates.Count), new ParallelOptions
        {
            MaxDegreeOfParallelism = 4,
            CancellationToken = cancellationToken
        }, async (index, ct) =>
        {
            var project = candidates[index];
            var inspection = await InspectAsync(project, ct);
            if (inspection is { Snapshot: null, BlockedReason: null }) return;
            var slot = _slots.GetOrAdd(project.Id, static _ => new ScanSlot());
            await slot.StateLock.WaitAsync(ct);
            try { statuses[index] = Status(project, inspection, await ReadStateAsync(project, ct), slot); }
            finally { slot.StateLock.Release(); }
        });
        return statuses.OfType<RepoMemoryStatusDto>().ToArray();
    }
}
