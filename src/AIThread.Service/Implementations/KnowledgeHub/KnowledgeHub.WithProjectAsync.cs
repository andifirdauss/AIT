using System.Text.Json;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private async Task<T> WithProjectAsync<T>(Guid projectId, bool requireEnabled, Func<Session, Task<T>> action, CancellationToken ct)
    {
        var gate = _gates.GetOrAdd(projectId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(x => x.Id == projectId, ct)
                ?? throw new AppValidationException(Lang.T("Proyek tidak ditemukan.", "Project not found."));
            var path = Path.Combine(_directory, $"{projectId:N}.json");
            var state = File.Exists(path) ? JsonSerializer.Deserialize<State>(await File.ReadAllTextAsync(path, ct), Json)! : new State();
            if (state.Key.Length > 0 && (state.Key != project.ProjectKey || !string.Equals(state.Root, project.RootPath, StringComparison.OrdinalIgnoreCase)))
            {
                state.Enabled = false;
                state.Changes.Clear();
                state.Reports.Clear();
                state.Requests.Clear();
                state.Activities.Clear();
                state.LastPreparedAt = state.LastActivityAt = null;
                state.LastActivity = null;
                _prepared.TryRemove(projectId, out _);
                state.Warnings = [Lang.T("Identitas proyek berubah. Aktifkan kembali Knowledge Hub.",
                    "Project identity changed. Enable Knowledge Hub again.")];
            }
            if (requireEnabled && !state.Enabled)
                throw new AppValidationException(Lang.T("Knowledge Hub belum aktif untuk proyek ini.", "Knowledge Hub is not enabled for this project."));
            return await action(new Session(project, state, path));
        }
        finally { gate.Release(); }
    }
}
