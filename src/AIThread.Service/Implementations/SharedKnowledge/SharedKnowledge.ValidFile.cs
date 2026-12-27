using AIThread.Common.Enums;
using AIThread.Service.Memory;
using AIThread.Service.Security;

namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge
{
    private bool ValidFile(string path)
    {
        // Git tree paths use '/' even on Windows. Reject rooted paths, aliases, traversal and device streams
        // independently of this machine's OS. Never touch the local filesystem to validate a team row.
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4096 || !path.All(c => char.IsLetterOrDigit(c)
            || c is '/' or '-' or '_' or '.' or '+' or ' ' or '(' or ')' or '[' or ']')) return false;
        foreach (var part in path.Split('/'))
            if (part.Length == 0 || part[0] == ' ' || part[^1] is ' ' or '.'
                || part.Equals(".git", StringComparison.OrdinalIgnoreCase) || part.Equals(".aithread", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith(".env", StringComparison.OrdinalIgnoreCase)) return false;
        var extension = Path.GetExtension(path);
        return (extension.Equals(".md", StringComparison.OrdinalIgnoreCase) || extension.Equals(".rst", StringComparison.OrdinalIgnoreCase)
            || CodeMapHeuristics.IsMappable(path) && CodeMapHeuristics.Layer(path) != MemoryLayer.Infra)
            && !SecretPaths.IsProtected(path, null, null) && Clean(path);
    }
}
