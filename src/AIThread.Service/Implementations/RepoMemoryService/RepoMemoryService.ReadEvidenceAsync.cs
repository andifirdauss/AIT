using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private async Task<IReadOnlyList<Evidence>> ReadEvidenceAsync(string root, IReadOnlyList<SourceFile> files,
        WorkspaceScope scope, CancellationToken cancellationToken)
    {
        // Read immutable Git blobs, not working-tree files. Blob sizes and the number of files are bounded upstream.
        var result = new List<Evidence>(files.Count);
        foreach (var file in files)
        {
            var blob = await ReadGitAsync(root, ["cat-file", "blob", file.Blob], cancellationToken);
            if (!blob.Ok) throw new AppValidationException(LocalCheckoutRequired);
            var text = blob.Output;
            if (text.Contains('\0') || string.IsNullOrWhiteSpace(text) || text.StartsWith("version https://git-lfs.github.com/spec/v1", StringComparison.Ordinal)) continue;
            // Redact the entire bounded file before truncating, so truncation never cuts a credential before masking it.
            text = secrets.RedactFile(Path.Combine(root, file.Path), text, scope.Secrets.Keys);
            if (text.Length > 8_000)
            {
                var boundary = text.LastIndexOf('\n', 7_999);
                text = text[..(boundary > 0 ? boundary : 8_000)];
            }
            var lines = 1;
            foreach (var c in text) if (c == '\n') lines++;
            result.Add(new Evidence(file, text, lines));
        }
        return result;
    }
}
