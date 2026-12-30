using System.Diagnostics;
using System.Text;
using AIThread.Service.Security;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

// A per-pass stamp of the manifests, lockfiles and settings on a source file's directory chain.
// Never walk the project. Hash each applicable directory once; an incomplete stamp cannot validate evidence.
internal sealed class WorkingInputs(WorkspaceScope scope)
{
    private readonly Dictionary<string, string?> _stamps = new(StringComparer.Ordinal);
    private int _remainingEntries = 2_000, _remainingInputs = 64;
    private long _remainingBytes = 8_000_000;
    private TimeSpan _remaining = TimeSpan.FromMilliseconds(200);

    // For a normal clone also check the live HEAD (including an unborn or detached branch). A worktree's
    // .git pointer is not permission to open arbitrary paths: use the branch already resolved at thread start.
    internal static string? Repository(string root, string? branch, string? commit)
    {
        var git = Path.Combine(root, ".git");
        try
        {
            if (Directory.Exists(git))
            {
                var head = Path.Combine(git, "HEAD");
                if (Linked(git) || Linked(head)) return null;
                return EvidenceFile.Digest(head, 4_096);
            }
            if (string.IsNullOrEmpty(branch)) return File.Exists(git) ? null : string.Empty;
            return branch == "HEAD" ? commit is null ? null : EvidenceFile.Hash(commit) : EvidenceFile.Hash(branch);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }

        static bool Linked(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }

    internal static bool IsInput(string name) => ProjectLocator.IsManifest(name) || SecretRules.IsConfigFile(name) ||
        name.EndsWith(".config", StringComparison.OrdinalIgnoreCase) || name.Contains(".config.", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) || name.StartsWith("tsconfig", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(name).ToLowerInvariant() is ".lock" or ".lockb" or ".props" or ".targets" or ".sum" ||
        name.ToLowerInvariant() is "global.json" or "packages.lock.json" or "package-lock.json" or "npm-shrinkwrap.json" or
            "config.json" or "settings.json" or "launchsettings.json" or "package.resolved";

    internal string? Stamp(string full, CancellationToken token = default)
    {
        var directory = Path.GetDirectoryName(full)!;
        if (_stamps.TryGetValue(directory, out var cached)) return cached;
        var started = Stopwatch.GetTimestamp();
        try { return Visit(directory, 0); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
        finally { _remaining -= Stopwatch.GetElapsedTime(started); }

        string? Visit(string folder, int depth)
        {
            if (_stamps.TryGetValue(folder, out var previous)) return previous;
            if (depth > 16 || _stamps.Count >= 48 || Stopwatch.GetElapsedTime(started) >= _remaining) return null;
            var parent = folder == scope.Root ? string.Empty : Path.GetDirectoryName(folder) is { } up ? Visit(up, depth + 1) : null;
            if (parent is null) return null;
            var inputs = new List<string>();
            foreach (var path in Directory.EnumerateFiles(folder))
            {
                token.ThrowIfCancellationRequested();
                if (--_remainingEntries < 0 || Stopwatch.GetElapsedTime(started) >= _remaining) return null;
                if (!IsInput(Path.GetFileName(path))) continue;
                if (--_remainingInputs < 0 || !CallSiteSearch.IsReadable(scope, path) || SecretPaths.IsProtected(path, null, null)) return null;
                inputs.Add(path);
            }
            if (inputs.Count == 0) return _stamps[folder] = parent;
            inputs.Sort(StringComparer.Ordinal);
            var stamp = new StringBuilder(parent);
            foreach (var path in inputs)
            {
                token.ThrowIfCancellationRequested();
                if (Stopwatch.GetElapsedTime(started) >= _remaining ||
                    EvidenceFile.Digest(path, ref _remainingBytes) is not { } hash) return null;
                stamp.Append(EvidenceFile.PathKey(path)).Append(hash);
            }
            return _stamps[folder] = EvidenceFile.Hash(stamp.ToString());
        }
    }
}
