using AIThread.Common.DTOs;
using AIThread.Service.Workspace;

namespace AIThread.Service.Interfaces;

public interface IThreadArtifacts
{
    // A successful write must outlive cancellation. Returns a logged warning on failure, never a workspace path to read back.
    Task<string?> ArchiveAsync(Guid threadId, WorkspaceScope scope, string fullPath, byte[]? content = null);
    Task<ThreadArtifactIndexDto> ListAsync(Guid threadId, CancellationToken cancellationToken = default);
    Task<ThreadArtifactDownload?> OpenAsync(Guid threadId, Guid versionId, CancellationToken cancellationToken = default);
}

// The caller owns the open file until the response finishes. Only authenticated chunks reach the destination.
public sealed class ThreadArtifactDownload(ThreadArtifactDto version, Stream file, Func<Stream, CancellationToken, Task> copy) : IAsyncDisposable
{
    public ThreadArtifactDto Version => version;
    public Task CopyToAsync(Stream destination, CancellationToken cancellationToken = default) => copy(destination, cancellationToken);
    public ValueTask DisposeAsync() => file.DisposeAsync();
}
