using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private async Task<State> LoadAsync(CancellationToken ct)
    {
        var path = Path.Combine(_dir, "links.json");
        State state = new();
        if (File.Exists(path))
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            state = await JsonSerializer.DeserializeAsync<State>(input, cancellationToken: ct) ?? new();
        }
        await using var db = await factory.CreateDbContextAsync(ct);
        var nodes = await db.Projects.AsNoTracking().Select(p => new Node(p.Id, p.ProjectKey, p.Name, p.RootPath)).ToDictionaryAsync(p => p.Id, ct);
        foreach (var id in state.Entries.Keys.Where(id => !nodes.ContainsKey(id)).ToArray()) state.Entries.Remove(id);
        foreach (var (id, node) in nodes)
        {
            if (!state.Entries.TryGetValue(id, out var entry) || entry.Owner.Key != node.Key || !Eq.Equals(entry.Owner.Root, node.Root))
                state.Entries[id] = new Entry(node);
            else entry.Owner = node;
        }
        return state;
    }
}
