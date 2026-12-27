using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubTimelineDto> TimelineAsync(Guid projectId, int take, CancellationToken ct) =>
        WithProjectAsync(projectId, true, session =>
        {
            var items = session.State.Activities;
            return Task.FromResult(new HubTimelineDto(projectId, items.TakeLast(Math.Clamp(take, 1, 200)).Reverse().ToArray(), items.Count));
        }, ct);
}
