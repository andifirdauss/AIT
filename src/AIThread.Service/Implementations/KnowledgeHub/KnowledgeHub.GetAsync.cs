using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubProjectDto> GetAsync(Guid projectId, CancellationToken ct) =>
        WithProjectAsync(projectId, false, s => Task.FromResult(View(s)), ct);
}
