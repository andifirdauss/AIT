using System.Text.Json;
using AIThread.Common.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private async Task EnabledProjectsAsync(Action<Project, State> visit, CancellationToken ct)
    {
        var policy = GetPolicy();
        if (policy.Revision != Guid.Empty && !policy.Enabled || !Directory.Exists(_directory)) return;
        var ids = Directory.EnumerateFiles(_directory, "*.json").Select(Path.GetFileNameWithoutExtension)
            .Select(name => Guid.TryParseExact(name, "N", out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToArray();
        if (ids.Length == 0) return;
        await using var db = await factory.CreateDbContextAsync(ct);
        var projects = await db.Projects.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new Project { Id = p.Id, Name = p.Name, RootPath = p.RootPath, ProjectKey = p.ProjectKey }).ToListAsync(ct);
        foreach (var p in projects)
        {
            try
            {
                await using var stream = new FileStream(Path.Combine(_directory, $"{p.Id:N}.json"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var state = await JsonSerializer.DeserializeAsync<State>(stream, Json, ct);
                if (state is { Enabled: true } && state.PolicyRevision == policy.Revision && MatchesProject(state, p))
                    visit(p, state);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { /* Never watch without valid consent. */ }
        }
    }
}
