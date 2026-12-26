namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task RefreshAsync(Guid projectId, CancellationToken ct) =>
        WithProjectAsync(projectId, false, async session =>
        {
            if (session.State.Enabled && session.State.Options.Files) await ExchangeAsync(session, ct);
            return true;
        }, ct);
}
