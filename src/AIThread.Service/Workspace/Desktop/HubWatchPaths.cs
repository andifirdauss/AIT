using AIThread.Service.Desktop;
using AIThread.Service.Memory;
using AIThread.Service.Security;

namespace AIThread.Service.Workspace.Desktop;

// The same boundary applies to local events, Git names and paths supplied by a desktop client.
// Never open a project file (not even a deleted file's replacement) to decide whether to report it.
public static class HubWatchPaths
{
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "vendor", "vendors", "third_party", "third-party", "thirdparty", "bower_components", "venv", "dist", "build",
        "coverage", "target", "out", "logs", "secrets", "credentials", "UserSecrets", "private-keys", "chat-history",
        "package-lock.json", "composer.lock", "web.config", "app.config", "nuget.config", "settings.local.json"
    };

    private static readonly HashSet<string> OtherExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".mdx", ".txt", ".rst", ".json", ".jsonc", ".yaml", ".yml", ".toml", ".xml", ".graphql", ".proto",
        ".c", ".h", ".cc", ".cpp", ".cxx", ".hpp", ".m", ".mm", ".lua", ".kts", ".groovy", ".gradle", ".r", ".pl",
        ".mts", ".cts", ".astro", ".twig", ".hbs", ".ejs", ".erb", ".jsp", ".feature", ".tf", ".bicep", ".fsx"
    };

    private static readonly string[] SensitivePrefixes =
    [
        "appsettings", "connectionstrings", "credentials.", "credentials-", "client_secret", "service-account", "service_account",
        "secret.", "secrets.", "password.", "passwords.", "token.json", "tokens.json", "kubeconfig", "id_rsa"
    ];

    public static bool IsSource(string root, string relative)
    {
        var path = relative.Replace('\\', '/');
        return IsCandidate(path) && IsSafeFile(root, path);
    }

    // Cheap first pass on the watcher thread: no disk work, including for ignored build bursts.
    internal static bool IsCandidate(string path)
    {
        if (path.Length is 0 or > 400 || path[0] is '/' or '.' || path.Contains(':') || path.Contains('�') || path.Any(char.IsControl))
            return false;
        foreach (var part in path.Split('/'))
        {
            if (part.Length == 0 || part[0] is '.' or '~' or ' ' || part[^1] is '.' or ' ' || Excluded.Contains(part)
                || WorkspaceScope.IsIgnoredDirectoryName(part)) return false;
        }
        if (path.Contains("wwwroot/lib/", StringComparison.OrdinalIgnoreCase)) return false;
        var name = Path.GetFileName(path);
        if (name.EndsWith(".bundle.js", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".min.mjs", StringComparison.OrdinalIgnoreCase)
            || name.Contains(".secret.", StringComparison.OrdinalIgnoreCase) || name.Contains(".secrets.", StringComparison.OrdinalIgnoreCase)
            || name.Contains(".credentials.", StringComparison.OrdinalIgnoreCase) || name.Contains("-adminsdk-", StringComparison.OrdinalIgnoreCase)
            || name.Contains(".env.", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var prefix in SensitivePrefixes)
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        return OtherExtensions.Contains(Path.GetExtension(name)) || CodeMapHeuristics.IsMappable(name);
    }

    internal static bool IsSafeFile(string root, string path)
    {
        // Missing components are valid for deletes/renames. Reject links even in intermediate folders.
        try
        {
            if (SecretPaths.IsProtected(Path.Combine(root, path), null, null)
                || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return false;
            if (File.Exists(HubFiles.SafePath(root, ProjectKeyResolver.OverrideFile)) && SecretPolicy.Load(root).Denies(path)) return false;
            return !Directory.Exists(HubFiles.SafePath(root, path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or Models.AppValidationException)
        {
            return false;
        }
    }
}
