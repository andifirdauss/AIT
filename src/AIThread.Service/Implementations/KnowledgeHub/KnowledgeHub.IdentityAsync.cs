using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubIdentityDto> IdentityAsync(Guid projectId, string source, CancellationToken ct) =>
        DesktopRequestAsync(projectId, source, "identity", (session, access) => Task.FromResult(new HubIdentityDto(
            Mask(session.Project.Name), access.Knowledge, access.Database)), ct);
}
