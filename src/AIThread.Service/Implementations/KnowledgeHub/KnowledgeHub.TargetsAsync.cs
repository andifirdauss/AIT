using System.Text.Json;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    public async Task<IReadOnlyList<HubWatchTarget>> TargetsAsync(CancellationToken ct)
    {
        if (!Directory.Exists(_directory)) return [];
        var ids = Directory.EnumerateFiles(_directory, "*.json").Select(Path.GetFileNameWithoutExtension)
            .Select(name => Guid.TryParseExact(name, "N", out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToArray();
        if (ids.Length == 0) return [];
        await using var db = await factory.CreateDbContextAsync(ct);
        var projects = await db.Projects.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.RootPath, p.ProjectKey }).ToListAsync(ct);
        var targets = new List<HubWatchTarget>();
        foreach (var p in projects)
        {
            try
            {
                await using var stream = new FileStream(Path.Combine(_directory, $"{p.Id:N}.json"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var state = await JsonSerializer.DeserializeAsync<State>(stream, Json, ct);
                if (state is { Enabled: true } && state.Key == p.ProjectKey && state.Root == p.RootPath)
                    targets.Add(new HubWatchTarget(p.Id, p.RootPath, state.Options.Files));
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { /* Never watch without valid consent. */ }
        }
        return targets;
    }
}
