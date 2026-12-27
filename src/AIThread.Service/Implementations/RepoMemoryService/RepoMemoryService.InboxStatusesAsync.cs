using AIThread.Common.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    // Ringkasan hanya membaca checkpoint. Tidak perlu membuka checkout, Git atau jaringan tiap kali tab mendapat fokus.
    public async Task<IReadOnlyList<RepoMemoryStatusDto>> InboxStatusesAsync(CancellationToken cancellationToken)
    {
        await using var db = await projects.CreateDbContextAsync(cancellationToken);
        var registered = await db.Projects.AsNoTracking().OrderBy(p => p.Name)
            .Select(p => new RepoProject(p.Id, p.Name, p.RootPath, p.ProjectKey, p.ProjectKeySource)).ToListAsync(cancellationToken);
        var results = new List<RepoMemoryStatusDto>(registered.Count);
        foreach (var project in registered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var slot = _slots.GetOrAdd(project.Id, static _ => new ScanSlot());
            await slot.StateLock.WaitAsync(cancellationToken);
            try
            {
                var state = await ReadStateAsync(project, cancellationToken);
                results.Add(Status(project, new Inspection(null, null), state, slot));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                logger.LogWarning("Cannot read inbox checkpoint for {ProjectId} ({Kind}).", project.Id, e.GetType().Name);
            }
            finally { slot.StateLock.Release(); }
        }
        return results;
    }
}
