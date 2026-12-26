namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<string> ContextAsync(Guid projectId, string? query, CancellationToken ct) =>
        WithProjectAsync(projectId, true, session => ReadAsync(session, "ait_get_context", query, ct), ct);
}
