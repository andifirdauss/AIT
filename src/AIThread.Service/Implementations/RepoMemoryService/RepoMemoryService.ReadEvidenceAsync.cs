using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private async Task<IReadOnlyList<Evidence>> ReadEvidenceAsync(string root, IReadOnlyList<SourceFile> files,
        WorkspaceScope scope, CancellationToken cancellationToken, bool deep = false)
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
            // Cut after masking. Long single lines may need several parts on the same source line.
            var line = 1;
            for (var start = 0; start < text.Length;)
            {
                var end = Math.Min(start + 8_000, text.Length);
                if (end < text.Length)
                {
                    var newline = text.LastIndexOf('\n', end - 1, end - start);
                    if (newline >= start) end = newline + 1;
                    else if (char.IsHighSurrogate(text[end - 1])) end--;
                }
                var part = text[start..end];
                var next = line + part.AsSpan().Count('\n');
                if (!string.IsNullOrWhiteSpace(part))
                    result.Add(new Evidence(file, part, line, part.EndsWith('\n') ? next - 1 : next));
                if (!deep) break;
                start = end;
                line = next;
            }
        }
        return result;
    }
}
