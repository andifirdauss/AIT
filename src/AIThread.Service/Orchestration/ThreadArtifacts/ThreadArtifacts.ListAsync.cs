using AIThread.Common.DTOs;
using AIThread.Service.Desktop;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadArtifacts
{
    public async Task<ThreadArtifactIndexDto> ListAsync(Guid threadId, CancellationToken cancellationToken = default)
    {
        var versions = new List<ThreadArtifactDto>();
        var incomplete = false;
        try
        {
            var directory = Path.Combine(_root, threadId.ToString("N"));
            DesktopStore.CheckPath(directory);
            foreach (var path in Directory.EnumerateFiles(directory, "*.ait"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id)) continue;
                await using var download = await OpenAsync(threadId, id, cancellationToken);
                if (download is null) incomplete = true;
                else versions.Add(download.Version);
            }
        }
        catch (DirectoryNotFoundException) { /* This thread has no backups. */ }
        catch (Exception ex) when (StorageError(ex)) { incomplete = true; }

        versions.Sort((a, b) => b.SavedAt.CompareTo(a.SavedAt));
        return new ThreadArtifactIndexDto(versions, incomplete);
    }
}
