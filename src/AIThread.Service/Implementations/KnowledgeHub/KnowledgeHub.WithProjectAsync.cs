using System.Text.Json;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private async Task<T> WithProjectAsync<T>(Guid projectId, bool requireEnabled, Func<Session, Task<T>> action, CancellationToken ct,
        bool skipMissing = false, Project? removed = null)
    {
        var gate = _gates.GetOrAdd(projectId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var project = removed;
            if (project is null)
            {
                await using var db = await factory.CreateDbContextAsync(ct);
                project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(x => x.Id == projectId, ct);
                if (project is null)
                {
                    if (skipMissing) return default!;
                    throw new AppValidationException(Lang.T("Proyek tidak ditemukan.", "Project not found."));
                }
            }
            var path = Path.Combine(_directory, $"{projectId:N}.json");
            var state = File.Exists(path) ? JsonSerializer.Deserialize<State>(await File.ReadAllTextAsync(path, ct), Json) ?? throw new JsonException() : new State();
            if (state.Key.Length > 0 && !MatchesProject(state, project))
            {
                state.Enabled = false;
                state.Changes.Clear();
                state.Reports.Clear();
                state.Requests.Clear();
                state.Activities.Clear();
                state.LastPreparedAt = state.LastActivityAt = state.LastNotice = null;
                state.LastActivity = state.LastKind = null;
                _prepared.TryRemove(projectId, out _);
                state.Warnings = [Lang.T("Identitas proyek berubah. Periksa koneksi di menu Knowledge Hub.",
                    "Project identity changed. Check the connection in the Knowledge Hub menu.")];
            }
            var session = new Session(project, state, path);
            if (requireEnabled)
            {
                if (!IsActive(state))
                    throw new AppValidationException(Lang.T("Knowledge Hub belum aktif untuk proyek ini.", "Knowledge Hub is not enabled for this project."));
                CheckProject(session);
            }
            return await action(session);
        }
        finally { gate.Release(); }
    }
}
