using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Discovery;

public sealed partial class RepositoryDiscovery
{
    private async Task SaveAsync(State state, CancellationToken ct)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "links.json");
        var temp = path + ".tmp";
        try
        {
            await using (var output = File.Create(temp))
                await JsonSerializer.SerializeAsync(output, state, cancellationToken: ct);
            File.Move(temp, path, true);
            UpdateWatchTargets(state);
        }
        finally { File.Delete(temp); }
    }
}
