using System.Text.RegularExpressions;
using AIThread.Service.Security;

namespace AIThread.API.Infrastructure;

internal static class RepoSources
{
    private static readonly HashSet<string> Ignore = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", "vendor", "packages", "dist", "build", "coverage", "target", "tests", "test", "__tests__", "out", "generated"
    };
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".cs", ".cshtml", ".html", ".js", ".ts", ".jsx", ".tsx", ".vue", ".razor", ".sql" };
    private static readonly Regex Sensitive = new(@"secret|passwd|password|credential|privatekey|api[-_]?key|appsettings|connectionstring|\.config\.|\.min\.|\.g\.cs|\.designer\.|\.spec\.|\.test\.|tests$|token|ghp_|sk-|AKIA[0-9A-Z]{16}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private const FileAttributes Skip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Device;

    internal static RepoGraph.Coverage Scan(Guid id, string path, HashSet<string> boundaries,
        Func<string, string, bool> consume, CancellationToken ct)
    {
        int files = 0, entries = 0, bytes = 0;
        bool partial = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//")) return new(id, 0, true);
            var root = new DirectoryInfo(path);
            if (!root.Exists || root.Parent == null || SecretPaths.IsProtected(root.FullName, null, null)) return new(id, 0, true);
            for (var ancestor = root; ancestor != null; ancestor = ancestor.Parent)
                if ((ancestor.Attributes & FileAttributes.ReparsePoint) != 0) return new(id, 0, true);
            var config = new DirectoryInfo(Path.Combine(root.FullName, ".aithread"));
            var manifest = new FileInfo(Path.Combine(config.FullName, "project.json"));
            if (config.Exists && config.Attributes.HasFlag(FileAttributes.ReparsePoint)
                || manifest.Exists && (manifest.Attributes.HasFlag(FileAttributes.ReparsePoint) || manifest.Length > 65536)) return new(id, 0, true);
            var policy = SecretPolicy.Load(root.FullName);
            var pending = new Queue<DirectoryInfo>();
            pending.Enqueue(root);
            while (pending.TryDequeue(out var folder))
            {
                ct.ThrowIfCancellationRequested();
                var batch = folder.EnumerateFileSystemInfos().Take(30001 - entries).OrderBy(f => f.Name, StringComparer.Ordinal);
                foreach (var item in batch)
                {
                    ct.ThrowIfCancellationRequested();
                    if (++entries > 30000 || files >= 3000 || bytes >= 12 * 1024 * 1024) return new(id, files, true);
                    if (item.Name.StartsWith('.') || item.Name.Contains('\\') || (item.Attributes & Skip) != 0
                        || Ignore.Contains(item.Name) || Sensitive.IsMatch(item.Name) || item.Name.Any(char.IsControl)) continue;
                    var relative = Path.GetRelativePath(root.FullName, item.FullName).Replace('\\', '/');
                    if (relative.Length > 300 || policy.Denies(relative) || SecretPaths.IsProtected(item.FullName, null, null)) continue;
                    if (item is DirectoryInfo dir)
                    {
                        if (!boundaries.Contains(dir.FullName) && !relative.EndsWith("wwwroot/lib", StringComparison.OrdinalIgnoreCase)
                            && !Directory.Exists(Path.Combine(dir.FullName, ".git")) && !File.Exists(Path.Combine(dir.FullName, ".git"))) pending.Enqueue(dir);
                        continue;
                    }
                    if (!Extensions.Contains(item.Extension)) continue;
                    try
                    {
                        var size = ((FileInfo)item).Length;
                        if (size is 0 or > 262144) { partial |= size > 0; continue; }
                        using var stream = File.OpenRead(item.FullName);
                        var data = new byte[(int)size];
                        stream.ReadExactly(data);
                        bytes += data.Length;
                        if (data.AsSpan().Contains((byte)0)) { partial = true; continue; }
                        var source = System.Text.Encoding.UTF8.GetString(data).TrimStart('\uFEFF');
                        if (!consume(relative, SecretRules.Redact(source, false, policy.Keys, (_, _) => "_")))
                            return new(id, files, true);
                        files++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RegexMatchTimeoutException) { partial = true; }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { partial = true; }
        return new(id, files, partial);
    }
}
