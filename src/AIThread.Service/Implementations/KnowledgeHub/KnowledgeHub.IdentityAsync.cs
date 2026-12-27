namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<string> IdentityAsync(Guid projectId, string source, CancellationToken ct) =>
        DesktopRequestAsync(projectId, source, "identity", session => Task.FromResult(Mask(session.Project.Name)), ct);
}
