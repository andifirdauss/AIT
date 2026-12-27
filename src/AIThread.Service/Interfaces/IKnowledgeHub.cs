using System.Text.Json;
using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public sealed record HubWatchTarget(Guid ProjectId, string RootPath, bool Files);

public interface IKnowledgeHub
{
    Task<IReadOnlyList<HubWatchTarget>> TargetsAsync(CancellationToken ct);
    Task<HubProjectDto> GetAsync(Guid projectId, CancellationToken ct);
    Task<HubProjectDto> EnableAsync(Guid projectId, HubEnableRequest options, int port, CancellationToken ct);
    Task<HubProjectDto> DisableAsync(Guid projectId, CancellationToken ct, bool confirmed = true);
    Task<HubPreviewDto> PreviewAsync(Guid projectId, HubEnableRequest options, CancellationToken ct);
    Task<HubConnectionTestDto> TestAsync(Guid projectId, HubEnableRequest options, CancellationToken ct);
    Task ObserveAsync(Guid projectId, IReadOnlyList<string> files, string? commit, CancellationToken ct);
    Task RefreshAsync(Guid projectId, CancellationToken ct);
    Task<HubProjectDto> PrepareAsync(Guid projectId, CancellationToken ct);
    Task<string> IdentityAsync(Guid projectId, string source, CancellationToken ct);
    Task<string> ToolAsync(Guid projectId, string source, string name, JsonElement arguments, CancellationToken ct);
    Task<string> ContextAsync(Guid projectId, string? query, CancellationToken ct);
    Task<HubReportDto> ProposeAsync(Guid projectId, HubReportRequest report, CancellationToken ct);
    Task<HubProjectDto> ReviewAsync(Guid projectId, Guid reportId, bool approve, CancellationToken ct);
    Task<HubProjectSummaryDto> SummaryAsync(Guid projectId, CancellationToken ct);
    Task<HubTimelineDto> TimelineAsync(Guid projectId, int take, CancellationToken ct);
    Task<HubDiagnosticsDto> DiagnosticsAsync(Guid projectId, string? client, CancellationToken ct);
    Task<HubInboxDto> InboxAsync(CancellationToken ct);
}
