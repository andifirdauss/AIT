using System.Text.Json;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private async Task<Checkpoint> ReadStateAsync(RepoProject project, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_stateDirectory, $"{project.Id:N}.json");
        if (File.Exists(path))
        {
            await using var stream = File.OpenRead(path);
            var state = await JsonSerializer.DeserializeAsync<Checkpoint>(stream, cancellationToken: cancellationToken);
            if (state?.Key == project.Key) return state;
        }
        return new Checkpoint(project.Key, null, null, null, null);
    }
}
