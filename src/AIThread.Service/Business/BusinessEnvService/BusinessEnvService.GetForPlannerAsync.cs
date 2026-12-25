using AIThread.Common.DTOs;

namespace AIThread.Service.Business;

public sealed partial class BusinessEnvService
{
    public async Task<IReadOnlyList<BusinessEnvPageDto>> GetForPlannerAsync(Guid projectId, string environment, IReadOnlyList<Guid> pageIds,
        CancellationToken cancellationToken)
    {
        if (pageIds.Count == 0 || await KeyAsync(projectId, cancellationToken) is not { Length: > 0 } key) return [];
        await using var db = await store.CreateAsync(cancellationToken);
        // Recheck stored presence even for registered environments: their snapshot may predate a tracking update.
        var pages = await ComputedPagesAsync(db, key, environment, pageIds, cancellationToken);
        return pages.Select(p => new BusinessEnvPageDto(p.PageId, p.Environment, p.Module, p.Title, p.Slug, p.Summary,
            p.Version, null, p.UpdatedAt, BusinessMarkdown.ForPlanner(p.Content))).ToList();
    }
}
