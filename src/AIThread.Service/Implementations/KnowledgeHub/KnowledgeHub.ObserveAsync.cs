using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Workspace.Desktop;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task ObserveAsync(Guid projectId, IReadOnlyList<string> files, string? commit, CancellationToken ct) =>
        WithProjectAsync(projectId, false, session =>
        {
            var (p, state, _) = session;
            if (!state.Enabled) return Task.FromResult(false);
            var paths = files.Where(f => HubWatchPaths.IsSource(p.RootPath, f))
                .Select(f => Mask(f.Replace('\\', '/'))).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToArray();
            if (paths.Length == 0) return Task.FromResult(false);
            var now = clock.GetUtcNow().UtcDateTime;
            var previous = state.Changes.LastOrDefault();
            if (commit is not null && state.Changes.Any(c => c.Commit == commit)) return Task.FromResult(false);
            // Do not absorb new edits into an item that somebody has already reported.
            if (previous is { Commit: null } && commit is null && now - previous.CreatedAt < Burst
                && !state.Reports.Any(r => r.ChangeId == previous.Id) && previous.Files.Length < MaxFiles)
            {
                paths = previous.Files.Union(paths, StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToArray();
                state.Changes[^1] = previous with { Files = paths };
            }
            else
            {
                if (commit is not null)
                    state.Changes.RemoveAll(c => c.Commit is null && c.Files.All(f => paths.Contains(f, StringComparer.OrdinalIgnoreCase))
                        && !state.Reports.Any(r => r.ChangeId == c.Id));
                if (state.Changes.Count >= MaxQueue) state.Changes.RemoveAt(0);
                state.Changes.Add(new HubChangeDto(Guid.NewGuid(), paths, commit, now));
            }
            Notify(session, commit is null ? "files" : "commit", commit is null
                ? Lang.T("Perubahan file terdeteksi. Konteks AIT tersedia.", "File changes detected. AIT context is available.")
                : Lang.T("HEAD lokal berubah. Tinjau daftar file di Knowledge Hub.", "Local HEAD changed. Review the file list in Knowledge Hub."));
            return Task.FromResult(true);
        }, ct);
}
