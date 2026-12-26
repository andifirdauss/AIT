using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    // A manual retry has no Planner and therefore no brief, module map or wiki ranking to prepare.
    public async Task<IReadOnlyList<MemoryItemDto>> GetLessonsAsync(MemorySearch search, CancellationToken cancellationToken)
    {
        var projects = await LocalProjectsAsync(cancellationToken);
        var scope = projects.Find(search.ProjectId);
        if (scope?.Key is null) return [];
        return await LessonsAsync(projects, scope, await VisibleIndexAsync(scope, cancellationToken), search, cancellationToken);
    }
}
