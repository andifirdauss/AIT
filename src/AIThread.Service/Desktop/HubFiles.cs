using System.Security.Cryptography;
using System.Text;
using AIThread.Common.Localization;
using AIThread.Service.Workspace;

namespace AIThread.Service.Desktop;

// Do not export project knowledge into files tracked by Git, links, or user-maintained documents.
internal static class HubFiles
{
    internal const string Context = ".aithread/context/CONTEXT.md";
    internal const string Schema = ".aithread/context/report.schema.json";
    internal const string Inbox = ".aithread/inbox";
    internal const string SchemaText = """
        {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","additionalProperties":false,
         "required":["module","summary"],"properties":{
          "module":{"type":"string","minLength":1,"maxLength":100},"summary":{"type":"string","minLength":1,"maxLength":3000},
          "files":{"type":"array","maxItems":40,"items":{"type":"string"}},"keywords":{"type":"array","maxItems":16,"items":{"type":"string"}},
          "tests":{"type":"string","maxLength":500},"business":{"type":"boolean"},"commit":{"type":"string","pattern":"^[a-fA-F0-9]{40}([a-fA-F0-9]{24})?$"},
          "changeId":{"type":"string","format":"uuid"}}}
        """;

    private static readonly string[] LocalFiles = [Context, Schema, Inbox + "/"];
    private static readonly string[] CursorFiles = [".cursor/mcp.json", ".cursor/hooks.json", ".cursor/rules/ait-knowledge.mdc"];
    private static string Unsafe => Lang.T("Berkas Knowledge Hub harus lokal, tidak dilacak Git, dan bukan tautan. Periksa aturan Git dan izin folder.",
        "Knowledge Hub files must be local, untracked and not links. Check Git rules and folder permissions.");

    internal static Task<string?> IgnoreAsync(string root, bool cursor, bool files, CancellationToken ct) =>
        IgnoreAsync(root, cursor && files ? [.. LocalFiles, .. CursorFiles] : cursor ? CursorFiles : files ? LocalFiles : [], ct);

    internal static async Task<string?> IgnoreAsync(string root, string[] paths, CancellationToken ct)
    {
        if (paths.Length == 0) return null;
        var git = GitRoot(root);
        if (git is null) return null;
        try
        {
            var relative = Path.GetRelativePath(git, root).Replace('\\', '/');
            if (relative.IndexOfAny(['*', '[', ']', '?', '\n', '\r']) >= 0) return Unsafe;
            var prefix = relative == "." ? "/" : "/" + relative + "/";
            var exclude = SafePath(git, ".git/info/exclude");
            var patterns = paths.Select(x => prefix + x);
            var existing = File.Exists(exclude) ? await File.ReadAllLinesAsync(exclude, ct) : [];
            var missing = patterns.Except(existing, StringComparer.Ordinal).ToArray();
            if (missing.Length != 0 && Directory.Exists(Path.Combine(git, ".git")))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
                await File.AppendAllTextAsync(exclude, "\n# AIT Knowledge Hub\n" + string.Join('\n', missing) + "\n", ct);
            }
            return await IgnoredAsync(root, paths, ct) ? null : Unsafe;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Models.AppValidationException) { return Unsafe; }
    }

    private static string? GitRoot(string root)
    {
        for (var dir = new DirectoryInfo(root); dir is not null; dir = dir.Parent)
            if (Path.Exists(Path.Combine(dir.FullName, ".git"))) return dir.FullName;
        return null;
    }

    internal static async Task<bool> IgnoredAsync(string root, IEnumerable<string> paths, CancellationToken ct)
    {
        if (GitRoot(root) is null) return true;
        var list = paths as string[] ?? paths.ToArray();
        var result = await GitProcess.RunAsync(root, ["check-ignore", "-z", "--stdin"], ct,
            string.Join('\0', list) + '\0', localOnly: true);
        return result.Ok && GitProcess.Entries(result.Output).Count == list.Length;
    }

    internal static string SafePath(string root, string relative)
    {
        var path = Path.GetFullPath(root);
        DesktopStore.CheckPath(path);
        foreach (var part in relative.Split('/'))
        {
            if (part is "" or "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new IOException(Unsafe);
            path = Path.Combine(path, part);
            if (new FileInfo(path).LinkTarget is not null || Path.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(Unsafe);
        }
        return path;
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static void Write(string root, string name, string text, Dictionary<string, string> exports)
    {
        var path = SafePath(root, name);
        var exists = File.Exists(path);
        var hash = Hash(text);
        if (exists)
        {
            if (new FileInfo(path).Length > 128 * 1024) throw new IOException(Unsafe);
            var old = Hash(File.ReadAllText(path));
            if (old != hash && old != exports.GetValueOrDefault(name)) throw new IOException(Unsafe);
            if (old == hash) { exports[name] = hash; return; }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, path, exists);
            exports[name] = hash;
        }
        finally { File.Delete(temp); }
    }

    internal static bool Ready(string root, Dictionary<string, string> exports)
    {
        try
        {
            return Directory.Exists(SafePath(root, Inbox)) && Matches(Context) && Matches(Schema);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Models.AppValidationException) { return false; }

        bool Matches(string file)
        {
            if (!exports.TryGetValue(file, out var hash)) return false;
            var path = SafePath(root, file);
            return new FileInfo(path).Length <= 128 * 1024 && Hash(File.ReadAllText(path)) == hash;
        }
    }

    internal static string? Clean(string root, Dictionary<string, string> exports)
    {
        foreach (var file in new[] { Context, Schema })
        {
            if (!exports.TryGetValue(file, out var hash)) continue;
            try
            {
                var path = SafePath(root, file);
                if (File.Exists(path))
                {
                    if (new FileInfo(path).Length > 128 * 1024 || Hash(File.ReadAllText(path)) != hash) continue;
                    File.Delete(path);
                }
                else if (!Directory.Exists(root)) continue;
                exports.Remove(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Models.AppValidationException) { /* Report files left behind. */ }
        }
        return exports.Count == 0 ? null : Lang.T("Periksa berkas konteks lokal yang berubah atau tidak dapat dihapus.",
            "Check local context files that changed or could not be removed.");
    }
}
