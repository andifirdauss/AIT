using System.Security.Cryptography;
using System.Text.Json;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private async Task<Checkpoint> ReadStateAsync(RepoProject project, CancellationToken cancellationToken)
    {
        var target = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            project.RootPath,
            Memory = memory.Connection with { Password = null },
            Business = business.Connection with { Password = null }
        })));
        var path = Path.Combine(_stateDirectory, $"{project.Id:N}.json");
        if (File.Exists(path))
        {
            await using var stream = File.OpenRead(path);
            var state = await JsonSerializer.DeserializeAsync<Checkpoint>(stream, cancellationToken: cancellationToken);
            if (state is not null && state.Key == project.Key && (state.Target is null || state.Target == target))
                return state.Target is null ? state with { Target = target } : state;
        }
        return new Checkpoint(project.Key, null, null, null, null, Target: target);
    }
}
