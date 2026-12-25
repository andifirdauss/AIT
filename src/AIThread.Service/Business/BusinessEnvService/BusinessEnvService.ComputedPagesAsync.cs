using AIThread.Common.Entities;
using AIThread.Data.Memory;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Business;

public sealed partial class BusinessEnvService
{
    // Resolve eligible revisions from recorded presence without writing a snapshot. Used for automatic branches
    // and for ref-specific planner reads, restricted to the requested pages when supplied.
    private async Task<List<BusinessEnvPage>> ComputedPagesAsync(IBusinessMemoryDb db, string projectKey, string environment, IReadOnlyList<Guid>? pageIds,
        CancellationToken cancellationToken)
    {
        HashSet<Guid> tracked;
        HashSet<Guid> seen;
        await using (var git = await longStore.CreateGitAsync(cancellationToken))
        {
            tracked = await git.ThreadChanges.Where(c => c.ProjectKey == projectKey)
                .Select(c => c.Id).ToHashSetAsync(cancellationToken);
            seen = await git.ChangePresences.Where(p => p.ProjectKey == projectKey && p.Environment == environment)
                .Select(p => p.ThreadId).ToHashSetAsync(cancellationToken);
        }
        bool Holds(Guid thread) => !tracked.Contains(thread) || seen.Contains(thread);

        var query = db.BusinessPages.AsNoTracking().Where(p => p.ProjectKey == projectKey);
        if (pageIds is not null) query = query.Where(p => pageIds.Contains(p.Id));
        var pages = await query.Select(p => new { p.Id, p.Module, p.Slug, p.Version, p.Summary })
            .ToListAsync(cancellationToken);
        var ids = pages.Select(p => p.Id).ToList();
        var revisions = (await db.BusinessPageRevisions.AsNoTracking().Where(r => ids.Contains(r.PageId)).ToListAsync(cancellationToken))
            .ToLookup(r => r.PageId);

        var result = new List<BusinessEnvPage>();
        foreach (var page in pages)
        {
            var (best, threads) = BestRevision(revisions[page.Id], Holds);
            if (best is null) continue;
            result.Add(new BusinessEnvPage
            {
                Id = Guid.Empty,
                ProjectKey = projectKey,
                Environment = environment,
                PageId = page.Id,
                Module = page.Module,
                Title = best.Title,
                Slug = page.Slug,
                Summary = best.Version == page.Version ? page.Summary : null,
                Content = best.Content,
                Version = best.Version,
                SourceThreadIds = threads.Count == 0 ? null : string.Join(',', threads.Distinct()),
                CreatedAt = best.CreatedAt,
                UpdatedAt = best.CreatedAt
            });
        }
        return result;
    }
}
