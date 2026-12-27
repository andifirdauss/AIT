using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubReportDto> ProposeAsync(Guid projectId, HubReportRequest report, CancellationToken ct) =>
        WithProjectAsync(projectId, true, async session =>
        {
            var proposal = await RecordAsync(session, report, "web", ct);
            if (session.State.Options.AutoRefresh) await PrepareAsync(session, ct);
            return proposal;
        }, ct);
}
