using AIThread.Common.Localization;

namespace AIThread.Service.Discovery;

public static class RepositoryFolders
{
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", "vendor", "packages", "target", "build", "dist", "coverage", "__pycache__",
        "AppData", "System Volume Information", "$Recycle.Bin"
    };

    private static readonly HashSet<string> Markers = new(StringComparer.OrdinalIgnoreCase)
    {
        "package.json", "pom.xml", "build.gradle", "build.gradle.kts", "composer.json", "pyproject.toml",
        "go.mod", "Cargo.toml", "Gemfile", "pubspec.yaml", "setup.py", "requirements.txt"
    };

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".sln", ".slnx", ".csproj", ".fsproj", ".vbproj" };

    // Breadth first: siblings take priority. Count every entry, not only matches. Never open a file here.
    public static IReadOnlyList<string> Find(string workspace, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root;
        try { root = Validate(workspace); }
        catch (InvalidOperationException) { return []; }

        const int maxFolders = 512;
        var remaining = 12000;
        var found = new List<string>();
        var pending = new List<(string Path, int Depth)> { (root, 0) };
        for (var i = 0; i < pending.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (folder, depth) = pending[i];
            var firstChild = pending.Count;
            try
            {
                if (i != 0) Validate(folder);
                foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (--remaining < 0) return found;
                    if ((item.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                    var name = item.Name;
                    if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                        item is FileInfo && (Markers.Contains(name) || Extensions.Contains(item.Extension)))
                    {
                        found.Add(folder);
                        // A project is a boundary, not permission to enumerate its source tree.
                        pending.RemoveRange(firstChild, pending.Count - firstChild);
                        break;
                    }
                    if (depth < 3 && pending.Count < maxFolders && item is DirectoryInfo &&
                        !name.StartsWith('.') && !Ignored.Contains(name))
                        pending.Add((item.FullName, depth + 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // An inaccessible or moved sibling does not invalidate the other candidates.
            }
        }
        return found;
    }

    public static string Validate(string path)
    {
        try
        {
            var full = FullPath(path);
            // Inspect from the drive down, before touching anything under a possible junction.
            var root = Path.GetPathRoot(full)!;
            if (OperatingSystem.IsWindows() && new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
                throw UnsafeFolder();
            for (var end = root.Length; ; end++)
            {
                end = full.IndexOf(Path.DirectorySeparatorChar, end);
                var part = end < 0 ? full : full[..end];
                if ((File.GetAttributes(part) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw UnsafeFolder();
                if (end < 0) return full;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw UnsafeFolder();
        }
    }

    internal static string FullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.Any(char.IsControl) ||
            path.StartsWith('\\') || path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith("/\\", StringComparison.Ordinal) ||
            path.AsSpan(Path.GetPathRoot(path)!.Length).Contains(':')) throw UnsafeFolder();
        // GetFullPath expands existing Windows 8.3 aliases, including TEMP under a shortened username.
        // Reject unresolved aliases before comparing the normalized path to the system directories.
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full)!;
        if (root == full || full[root.Length..].Split(Path.DirectorySeparatorChar).Any(p =>
                p.EndsWith('.') || p.EndsWith(' ') || OperatingSystem.IsWindows() && p.Contains('~')))
            throw UnsafeFolder();

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (full.Equals(home, comparison) || full.Equals(Path.GetDirectoryName(home), comparison)) throw UnsafeFolder();
        foreach (var system in SystemFolders)
            if (system.Length > 0 && (full.Equals(system, comparison) || full.StartsWith(system + Path.DirectorySeparatorChar, comparison)))
                throw UnsafeFolder();
        return full;
    }

    private static readonly string[] SystemFolders = OperatingSystem.IsWindows()
        ? [Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.System),
           Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
           Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)]
        : ["/etc", "/usr", "/sys", "/proc", "/dev", "/bin", "/sbin", "/boot", "/lib", "/lib64", "/System", "/Library"];

    private static InvalidOperationException UnsafeFolder() => new(Lang.T(
        "Pilih folder lokal yang ada dan dapat diakses, bukan akar drive, folder utama pengguna, folder sistem, atau tautan.",
        "Choose an accessible local folder, not a drive root, home directory, system folder, or link."));

    public static bool Matches(string name, string other)
    {
        var left = Stem(name);
        return left.Length > 0 && left.Equals(Stem(other), StringComparison.OrdinalIgnoreCase);
    }

    private static string Stem(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var value = name.Trim().TrimEnd('/', '\\');
        value = value[(value.LastIndexOfAny(['/', '\\']) + 1)..];
        if (value.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) value = value[..^4];
        value = new string(value.Where(char.IsLetterOrDigit).ToArray());
        if (value.EndsWith("service", StringComparison.OrdinalIgnoreCase)) return value[..^7];
        if (value.EndsWith("api", StringComparison.OrdinalIgnoreCase)) return value[..^3];
        return value;
    }
}
