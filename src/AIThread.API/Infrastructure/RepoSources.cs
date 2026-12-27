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
    private static readonly Regex Sensitive = new(@"secret|passwd|password|credential|privatekey|api[-_]?key|appsettings|connectionstring|\.config\.|\.min\.|\.g\.cs|\.designer\.|token|ghp_|sk-|AKIA[0-9A-Z]{16}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Test = new(@"\.spec\.|\.test\.|tests$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TestFile = new(@"tests?\.(cs|java|kt|php)$|^test_.*\.py$|_test\.(py|go)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> ContractExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mjs", ".cjs", ".java", ".kt", ".py", ".go", ".php", ".proto", ".rs" };
    internal const int MaxBytes = 262144;
    private const FileAttributes Skip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Device;

    internal static HashSet<string> Boundaries(IEnumerable<string> registered)
    {
        var boundaries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in registered.Where(Path.IsPathFullyQualified))
        {
            try { boundaries.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { /* Invalid registration; Scan reports partial coverage. */ }
        }
        return boundaries;
    }

    internal static SecretPolicy? Policy(DirectoryInfo root)
    {
        if (!root.Exists || root.Parent == null || SecretPaths.IsProtected(root.FullName, null, null)) return null;
        for (var ancestor = root; ancestor != null; ancestor = ancestor.Parent)
            if ((ancestor.Attributes & FileAttributes.ReparsePoint) != 0) return null;
        var config = new DirectoryInfo(Path.Combine(root.FullName, ".aithread"));
        if (config.Exists && config.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        var manifest = new FileInfo(Path.Combine(config.FullName, "project.json"));
        if (manifest.Exists && (manifest.Attributes.HasFlag(FileAttributes.ReparsePoint) || manifest.Length > 65536)) return null;
        return SecretPolicy.Load(root.FullName);
    }

    private static bool Ignored(string name, bool tests) => name.StartsWith('.') || name.Contains('\\') || name.Any(char.IsControl)
        || Sensitive.IsMatch(name) || !tests && Test.IsMatch(name)
        || Ignore.Contains(name) && !(tests && (name.Equals("tests", StringComparison.OrdinalIgnoreCase)
            || name.Equals("test", StringComparison.OrdinalIgnoreCase) || name.Equals("__tests__", StringComparison.OrdinalIgnoreCase)));

    internal static bool ContractFile(string file) => Extensions.Contains(Path.GetExtension(file)) && !file.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
        || ContractExtensions.Contains(Path.GetExtension(file)) || ContractSpec.IsSpec(file);

    // Git also returns deletions. Check every segment (including missing, registered nested roots) before reading a blob or local input.
    internal static bool Allowed(string root, string file, SecretPolicy policy, HashSet<string> boundaries, bool tests = false)
    {
        if (file.Length is 0 or > 300 || file.Contains(':') || file.Contains('\uFFFD') || file.Contains("wwwroot/lib/", StringComparison.OrdinalIgnoreCase)
            || !ContractFile(file) || !tests && TestFile.IsMatch(Path.GetFileName(file)) || policy.Denies(file)) return false;
        var path = root;
        foreach (var name in file.Split('/'))
        {
            if (name.Length == 0 || name.EndsWith('.') || name.EndsWith(' ') || Ignored(name, tests)
                || OperatingSystem.IsWindows() && name.Contains('~')) return false;
            path = Path.Combine(path, name);
            if (boundaries.Contains(path) || SecretPaths.IsProtected(path, null, null) || policy.Denies(Path.GetRelativePath(root, path).Replace('\\', '/'))
                || new FileInfo(path).LinkTarget != null || Path.Exists(path) && (File.GetAttributes(path) & Skip) != 0
                || Directory.Exists(path) && Path.Exists(Path.Combine(path, ".git"))) return false;
        }
        return !Directory.Exists(path);
    }

    internal static RepoGraph.Coverage Scan(Guid id, string path, HashSet<string> boundaries,
        Func<string, string, bool> consume, CancellationToken ct, bool contracts = false)
    {
        int files = 0, entries = 0, bytes = 0;
        bool partial = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//")) return new(id, 0, true);
            var root = new DirectoryInfo(path);
            if (Policy(root) is not { } policy) return new(id, 0, true);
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
                    if ((item.Attributes & Skip) != 0 || Ignored(item.Name, false)) continue;
                    var relative = Path.GetRelativePath(root.FullName, item.FullName).Replace('\\', '/');
                    if (relative.Length > 300 || policy.Denies(relative) || SecretPaths.IsProtected(item.FullName, null, null)) continue;
                    if (item is DirectoryInfo dir)
                    {
                        if (!boundaries.Contains(dir.FullName) && !relative.EndsWith("wwwroot/lib", StringComparison.OrdinalIgnoreCase)
                            && !Directory.Exists(Path.Combine(dir.FullName, ".git")) && !File.Exists(Path.Combine(dir.FullName, ".git"))) pending.Enqueue(dir);
                        continue;
                    }
                    if (contracts ? !ContractFile(item.Name) || TestFile.IsMatch(item.Name) : !Extensions.Contains(item.Extension)) continue;
                    try
                    {
                        var size = ((FileInfo)item).Length;
                        if (size is 0 or > MaxBytes) { partial |= size > 0; continue; }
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
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RegexMatchTimeoutException or System.Text.Json.JsonException) { partial = true; }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { partial = true; }
        return new(id, files, partial);
    }
}
