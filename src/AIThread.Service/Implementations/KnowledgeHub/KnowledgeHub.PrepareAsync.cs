using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubProjectDto> PrepareAsync(Guid projectId, CancellationToken ct) =>
        WithProjectAsync(projectId, true, async session =>
        {
            await PrepareAsync(session, ct);
            return View(session);
        }, ct);

    private async Task PrepareAsync(Session session, CancellationToken ct)
    {
        if (session.State.Options.Files) await ExchangeAsync(session, ct);
        else
        {
            await WarmAsync(session, ct);
            Save(session);
        }
    }
}
