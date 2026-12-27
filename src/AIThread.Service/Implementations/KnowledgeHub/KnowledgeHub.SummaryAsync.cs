using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task<HubProjectSummaryDto> SummaryAsync(Guid projectId, CancellationToken ct) =>
        WithProjectAsync(projectId, true, session =>
        {
            var state = session.State;
            // A session is the most recent run of work without a 30-minute idle gap. Background
            // refreshes, reminders and diagnostic calls must not keep an old session alive.
            var work = state.Changes.Select(c => (c.Files, c.Commit, c.CreatedAt))
                .Concat(state.Reports.Select(r => (r.Files, r.Commit, r.CreatedAt)))
                .OrderByDescending(x => x.CreatedAt).ToArray();
            var start = DateTime.MinValue;
            var length = 0;
            foreach (var entry in work)
            {
                if (length > 0 && start - entry.CreatedAt >= TimeSpan.FromMinutes(30)) break;
                start = entry.CreatedAt;
                length++;
            }
            var reports = state.Reports.Where(r => r.CreatedAt >= start).ToArray();
            var pending = reports.Where(r => r.Status == "Pending").ToArray();
            var observed = state.Changes.Where(c => c.CreatedAt >= start).ToArray();
            // Approval removes the watcher item. Keep its files and commit in the session via the report.
            var current = work.Take(length);
            var commits = current.Select(x => x.Commit).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var files = current.SelectMany(x => x.Files).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToArray();
            var changes = observed.Select(c => c.Id).Concat(reports.Select(r => r.ChangeId).OfType<Guid>()).Distinct().Count();
            return Task.FromResult(new HubProjectSummaryDto(projectId, changes,
                observed.Count(c => !pending.Any(r => r.ChangeId == c.Id)), reports.Length, pending.Length,
                commits.Length, state.LastActivityAt, state.LastActivity, files, commits.Take(MaxFiles).ToArray(),
                reports.TakeLast(10).Reverse().ToArray()));
        }, ct);
}
