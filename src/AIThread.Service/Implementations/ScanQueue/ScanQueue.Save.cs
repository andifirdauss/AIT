using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class ScanQueue
{
    // History, not a work journal. Scan checkpoints are owned exclusively by RepoMemoryService.
    private bool Save(List<Job>? jobs = null)
    {
        var directory = stateDirectory ?? DefaultDirectory;
        var path = Path.Combine(directory, "jobs.json");
        var pending = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            Directory.CreateDirectory(directory);
            var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (output) JsonSerializer.Serialize(output, (jobs ?? _jobs).Select(j => j.Status));
                File.Move(pending, path, overwrite: true);
                return true;
            }
            finally { File.Delete(pending); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not save local scan history ({ErrorType}).", ex.GetType().Name);
            return false;
        }
    }
}
