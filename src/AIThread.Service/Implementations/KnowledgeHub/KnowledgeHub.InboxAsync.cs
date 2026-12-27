using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public async Task<HubInboxDto> InboxAsync(CancellationToken ct)
    {
        var items = new List<HubInboxItemDto>();
        await EnabledProjectsAsync((project, state) =>
        {
            foreach (var report in state.Reports)
                if (report.Status == "Pending") items.Add(new HubInboxItemDto(project.Id, project.Name, report));
        }, ct);
        items.Sort((a, b) => b.Report.CreatedAt.CompareTo(a.Report.CreatedAt));
        return new HubInboxDto(items.ToArray(), items.Count, clock.GetUtcNow().UtcDateTime);
    }
}
