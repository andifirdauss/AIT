using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    public async Task<BriefMemoryIndex> GetBriefIndexAsync(MemorySearch search, int recentTake, CancellationToken cancellationToken = default)
    {
        var projects = await LocalProjectsAsync(cancellationToken);
        var scope = projects.Find(search.ProjectId);
        var entries = await VisibleIndexAsync(scope, cancellationToken);
        var business = await BusinessIndexAsync(scope, cancellationToken);

        // The recent ranking has its own quotas and no focus modules or query, even for a follow-up.
        var relevant = await SearchAsync(search, scope, entries, business, cancellationToken);
        var recent = await SearchAsync(new MemorySearch(search.ProjectId, Take: recentTake), scope, entries, business, cancellationToken);
        return new BriefMemoryIndex(SummarizeModules(entries), relevant, recent)
        {
            Lessons = scope is null ? [] : await LessonsAsync(projects, scope, entries, search, cancellationToken)
        };
    }
}
