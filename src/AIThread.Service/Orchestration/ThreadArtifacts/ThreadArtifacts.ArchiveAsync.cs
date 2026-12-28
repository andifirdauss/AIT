using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Databases;
using AIThread.Service.Desktop;
using AIThread.Service.Interfaces;
using AIThread.Service.Workspace;
using Microsoft.AspNetCore.DataProtection;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadArtifacts
{
    public async Task<string?> ArchiveAsync(Guid threadId, WorkspaceScope scope, string fullPath, byte[]? content = null)
    {
        string warning;
        try
        {
            if (!ThreadArtifactPaths.CanArchive(scope, fullPath) || !File.Exists(fullPath) || scope.IsInside(_root) || scope.IsWritableOutside(_root))
                throw new UnauthorizedAccessException();
            var directory = Path.Combine(_root, threadId.ToString("N"));
            DesktopStore.CheckPath(directory);
            Directory.CreateDirectory(directory);
            DesktopStore.CheckPath(directory);

            await using var input = content is null ? File.OpenRead(fullPath) : null;
            if (input is not null && !ThreadArtifactPaths.SingleLink(input.SafeFileHandle)) throw new UnauthorizedAccessException();
            var length = content?.LongLength ?? input!.Length;
            var version = new ThreadArtifactDto(Guid.NewGuid(), scope.IsInside(fullPath) ? scope.ToRelative(fullPath) : Path.GetFileName(fullPath),
                DateTime.UtcNow, length);
            var path = Path.Combine(directory, $"{version.VersionId:N}.ait");
            DiskSpace.Ensure(path, length + 4096 + length / ChunkSize * 256, Reserve, "the output backup");
            var protector = protection.CreateProtector(Category, "v1", threadId.ToString("N"), version.VersionId.ToString("N"));
            var temp = path + ".tmp";
            var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
            try
            {
                await using (output)
                {
                    await WriteAsync(output, protector, version, content, input);
                    await output.FlushAsync();
                    output.Flush(flushToDisk: true);
                }
                DiskSpace.Ensure(path, 0, Reserve, "the output backup");
                File.Move(temp, path);
                return null;
            }
            catch
            {
                File.Delete(temp);
                throw;
            }
        }
        catch (DatabaseToolException)
        {
            warning = Lang.T("File ditulis tanpa cadangan. Kosongkan ruang disk agar tersisa 512 MiB, lalu salin file secara manual.",
                "File written without a backup. Free up space to leave 512 MiB available, then copy the file manually.");
        }
        catch (UnauthorizedAccessException)
        {
            warning = Lang.T("File ditulis tanpa cadangan. Periksa izin folder dan gunakan file lokal tanpa tautan atau kredensial.",
                "File written without a backup. Check folder permissions and use a local file without links or credentials.");
        }
        catch (Exception ex) when (StorageError(ex))
        {
            warning = Lang.T("File ditulis tanpa cadangan. Salin file secara manual dan periksa penyimpanan serta kunci proteksi AIT.",
                "File written without a backup. Copy it manually and check AIT storage and protection keys.");
        }
        activityLog.Warn(Category, warning, threadId);
        return warning;
    }
}
