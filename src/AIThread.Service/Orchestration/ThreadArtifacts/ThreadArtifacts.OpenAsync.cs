using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Service.Desktop;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.DataProtection;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadArtifacts
{
    public async Task<ThreadArtifactDownload?> OpenAsync(Guid threadId, Guid versionId, CancellationToken cancellationToken = default)
    {
        FileStream? file = null;
        try
        {
            var path = Path.Combine(_root, threadId.ToString("N"), $"{versionId:N}.ait");
            DesktopStore.CheckPath(path);
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            if (!ThreadArtifactPaths.SingleLink(file.SafeFileHandle)) throw new InvalidDataException();
            var protector = protection.CreateProtector(Category, "v1", threadId.ToString("N"), versionId.ToString("N"));
            var size = new byte[sizeof(int)];
            long sequence = 0;
            async Task<byte[]> FrameAsync(CancellationToken ct)
            {
                await file.ReadExactlyAsync(size, ct);
                var length = BitConverter.ToInt32(size);
                if (length is <= 0 or > ChunkSize + 4096 || length > file.Length - file.Position) throw new InvalidDataException();
                var bytes = new byte[length];
                await file.ReadExactlyAsync(bytes, ct);
                return protector.CreateProtector(FormattableString.Invariant($"frame:{sequence++}")).Unprotect(bytes);
            }

            var version = JsonSerializer.Deserialize<ThreadArtifactDto>(await FrameAsync(cancellationToken));
            if (version is null || version.VersionId != versionId || version.Bytes < 0 ||
                version.Bytes > file.Length - file.Position || version.Bytes == 0 && file.Position != file.Length)
                throw new InvalidDataException();

            async Task CopyAsync(Stream destination, CancellationToken ct)
            {
                for (long remaining = version.Bytes; remaining > 0;)
                {
                    var data = await FrameAsync(ct);
                    if (data.Length != Math.Min(ChunkSize, remaining)) throw new InvalidDataException();
                    remaining -= data.Length;
                    if (remaining == 0 && file.Position != file.Length) throw new InvalidDataException();
                    await destination.WriteAsync(data, ct);
                }
            }

            return new ThreadArtifactDownload(version, file, CopyAsync);
        }
        catch (Exception ex) when (StorageError(ex) || ex is OperationCanceledException)
        {
            if (file is not null) await file.DisposeAsync();
            if (ex is OperationCanceledException) throw;
            return null;
        }
    }
}
