using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Workspace.Desktop;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public Task ObserveAsync(Guid projectId, IReadOnlyList<string> files, string? commit, CancellationToken ct) =>
        WithProjectAsync(projectId, false, async session =>
        {
            var (p, state, _) = session;
            if (!IsActive(state) || !Directory.Exists(p.RootPath)) return false;
            var paths = files.Where(f => HubWatchPaths.IsSource(p.RootPath, f))
                .Select(f => Mask(f.Replace('\\', '/'))).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToArray();
            if (paths.Length == 0) return false;
            var now = clock.GetUtcNow().UtcDateTime;
            var previous = state.Changes.LastOrDefault();
            if (commit is not null && (state.Changes.Any(c => c.Commit == commit) || state.Reports.Any(r => r.Committed && r.Status == "Approved" && r.Commit == commit))) return false;
            // Do not absorb new edits into an item that somebody has already reported.
            if (previous is { Commit: null } && commit is null && now - previous.CreatedAt < Burst
                && !state.Reports.Any(r => r.ChangeId == previous.Id) && previous.Files.Length < MaxFiles)
            {
                var merged = previous.Files.Union(paths, StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToArray();
                if (merged.Length == previous.Files.Length) return false;
                paths = merged;
                state.Changes[^1] = previous with { Files = paths };
            }
            else
            {
                var reminded = false;
                if (commit is not null)
                {
                    var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    state.Changes.RemoveAll(c =>
                    {
                        if (c.Commit is not null || !c.Files.All(f => paths.Contains(f, StringComparer.OrdinalIgnoreCase))
                            || state.Reports.Any(r => r.ChangeId == c.Id)) return false;
                        if (c.Reminded) covered.UnionWith(c.Files);
                        return true;
                    });
                    reminded = covered.SetEquals(paths);
                }
                if (state.Changes.Count >= MaxQueue) state.Changes.RemoveAt(0);
                state.Changes.Add(new HubChangeDto(Guid.NewGuid(), paths, commit, now, reminded));
            }
            _prepared.TryRemove(projectId, out _);
            var names = Clip(string.Join(", ", paths), 360);
            Activity(session, commit is null ? HubActivityKind.File : HubActivityKind.Commit, "watch", commit is null
                ? Lang.T($"File berubah: {names}", $"Files changed: {names}") : $"Commit {commit}: {names}");
            Notify(session, commit is null ? "files" : "commit", commit is null
                ? Lang.T("Perubahan file terdeteksi. Konteks AIT tersedia.", "File changes detected. AIT context is available.")
                : Lang.T("HEAD lokal berubah. Tinjau daftar file di Knowledge Hub.", "Local HEAD changed. Review the file list in Knowledge Hub."));
            if (state.Options.AutoRefresh) await PrepareAsync(session, ct);
            return true;
        }, ct);
}
