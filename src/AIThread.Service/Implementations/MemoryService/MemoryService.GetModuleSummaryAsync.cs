using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    public async Task<IReadOnlyList<MemoryModuleSummary>> GetModuleSummaryAsync(Guid? projectId, CancellationToken cancellationToken = default)
    {
        var scope = (await LocalProjectsAsync(cancellationToken)).Find(projectId);
        return SummarizeModules(await VisibleIndexAsync(scope, cancellationToken));
    }
}
