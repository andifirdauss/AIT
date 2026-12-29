using AIThread.Common.Entities;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task DisconnectProjectAsync(Project project, CancellationToken ct) => WithProjectAsync(project.Id, false, session =>
    {
        DisconnectProject(session);
        return Task.FromResult(true);
    }, ct, removed: project);
}
