using System.Text.Json;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private async Task WriteStateAsync(Guid id, Checkpoint state, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_stateDirectory);
        var path = Path.Combine(_stateDirectory, $"{id:N}.json");
        var pending = path + ".tmp";
        try
        {
            await using (var stream = File.Create(pending))
                await JsonSerializer.SerializeAsync(stream, state, cancellationToken: cancellationToken);
            File.Move(pending, path, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }
}
