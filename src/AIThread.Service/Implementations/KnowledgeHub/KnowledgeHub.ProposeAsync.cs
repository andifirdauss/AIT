using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubReportDto> ProposeAsync(Guid projectId, HubReportRequest report, CancellationToken ct) =>
        WithProjectAsync(projectId, true, session => RecordAsync(session, report, "web", ct), ct);
}
