using System.Text.Json;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskService
{
    private async Task<T?> ReadTaskDataAsync<T>(Guid id, CancellationToken cancellationToken) where T : class
    {
        var path = Path.Combine(TaskDirectory(id), "task.json");
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                4096, FileOptions.Asynchronous);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        await using (stream)
        {
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken).ConfigureAwait(false)
                ?? throw new JsonException($"Task data does not match ID {id}.");
        }
    }
}
