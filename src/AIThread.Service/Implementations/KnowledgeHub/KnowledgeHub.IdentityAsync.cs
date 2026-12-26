namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<string> IdentityAsync(Guid projectId, string source, CancellationToken ct) =>
        WithProjectAsync(projectId, true, session =>
        {
            RequireClient(session.State, source);
            return Task.FromResult(Mask(session.Project.Name));
        }, ct);
}
