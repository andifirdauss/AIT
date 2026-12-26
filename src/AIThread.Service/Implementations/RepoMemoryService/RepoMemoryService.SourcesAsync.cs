using AIThread.Service.Memory;
using AIThread.Service.Models;
using AIThread.Service.Workspace;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private static async Task<List<SourceFile>> SourcesAsync(string root, string commit, WorkspaceScope scope, CancellationToken cancellationToken)
    {
        var tree = await ReadGitAsync(root, ["ls-tree", "-rlz", commit, "--", "."], cancellationToken);
        if (!tree.Ok) throw new AppValidationException(LocalCheckoutRequired);
        var files = new List<SourceFile>();
        foreach (var entry in GitProcess.Entries(tree.Output))
        {
            var tab = entry.IndexOf('\t');
            if (tab < 0) continue;
            var path = entry[(tab + 1)..];
            if (path.Contains('�') || path.Any(char.IsControl) || scope.IsIgnoredPath(path) || !SupportedPath(path)) continue;
            var header = entry[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (header is not ["100644" or "100755", "blob", var blob, var size]) continue;
            if (scope.IsProtected(Path.Combine(root, path))) continue;
            if (size == "BAD") throw new AppValidationException(LocalCheckoutRequired);
            if (!int.TryParse(size, out var bytes) || bytes is 0 or > 256_000) continue;
            files.Add(new SourceFile(path, blob, bytes, CodeMapHeuristics.Layer(path)));
        }
        return files;
    }

    private static bool SupportedPath(string path)
    {
        var parts = path.Split('/');
        if (parts.Any(p => p.Equals("vendor", StringComparison.OrdinalIgnoreCase) || p.Equals("third_party", StringComparison.OrdinalIgnoreCase)
                || p.Equals(".aithread", StringComparison.OrdinalIgnoreCase)) || path.EndsWith(".bundle.js", StringComparison.OrdinalIgnoreCase)) return false;
        var extension = Path.GetExtension(path);
        return extension.Equals(".md", StringComparison.OrdinalIgnoreCase) || extension.Equals(".rst", StringComparison.OrdinalIgnoreCase)
            || (CodeMapHeuristics.IsMappable(path) && CodeMapHeuristics.Layer(path) != AIThread.Common.Enums.MemoryLayer.Infra);
    }
}
