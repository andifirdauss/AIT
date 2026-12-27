using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubDiagnosticsDto> DiagnosticsAsync(Guid projectId, string? client, CancellationToken ct) =>
        WithProjectAsync(projectId, true, session =>
        {
            var rows = session.State.Requests.Where(x => string.IsNullOrWhiteSpace(client) || x.Client.Equals(client, StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => (x.Client, x.Operation))
                .Select(g => new HubRequestDiagnosticDto(g.Key.Client, g.Key.Operation, g.LongCount(), g.First().At, g.Last().At, g.Sum(x => x.Milliseconds)))
                .OrderByDescending(x => x.LastAt).ToArray();
            return Task.FromResult(new HubDiagnosticsDto(projectId, rows, clock.GetUtcNow().UtcDateTime));
        }, ct);
}
