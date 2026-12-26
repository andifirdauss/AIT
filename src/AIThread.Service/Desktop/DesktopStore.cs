using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.AspNetCore.DataProtection;

namespace AIThread.Service.Desktop;

// Per-user ownership records never live in the project: a checkout must not be able to claim an
// existing entry. Protect backups too, as other MCP servers may have private environment fields.
internal sealed class DesktopStore(string stateDirectory, Guid projectId)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private IDataProtectionProvider? _provider;

    internal bool Change(DesktopPart part, string path, JsonNode? next)
    {
        var receipt = Path.Combine(stateDirectory, projectId.ToString("N"), $"{part}.bin");
        var saved = Read(receipt);
        if (saved == null && next == null) return false;
        if (part == DesktopPart.CodexMcp && Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } home &&
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)).Equals(Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase))
            throw new AppValidationException(Lang.T("Folder .codex ini adalah CODEX_HOME. Pilih project lain.",
                "This .codex folder is CODEX_HOME. Select a different project."));
        var content = Read(path);
        if (content == null && next == null)
        {
            // A user may have deleted the whole file. Unlink must not resurrect it.
            Replace(receipt, saved, null);
            return false;
        }
        var text = content == null ? null : Utf8.GetString(content);
        var bom = text?.StartsWith('\uFEFF') == true;
        var current = bom ? text![1..] : text;
        var purpose = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
        var protector = Provider().CreateProtector("AIT.Desktop.v1", projectId.ToString("N"), part.ToString(), purpose);
        var prior = saved == null ? null : JsonSerializer.Deserialize<DesktopRegistration>(protector.Unprotect(saved))
                                         ?? throw new JsonException();
        var updated = DesktopConfig.Merge(part, projectId, current, prior, next);
        if (updated == current) return false;
        var replacement = updated == null ? null : Utf8.GetBytes(bom ? "\uFEFF" + updated : updated);
        if (next == null)
        {
            Replace(path, content, replacement);
            Replace(receipt, saved, null);
            return true;
        }

        var original = prior == null ? current : prior.Original;
        var registration = protector.Protect(JsonSerializer.SerializeToUtf8Bytes(new DesktopRegistration(original, next)));
        Replace(receipt, saved, registration);
        try
        {
            Replace(path, content, replacement);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AppValidationException)
        {
            Replace(receipt, registration, saved);
            throw;
        }
        return true;
    }

    private IDataProtectionProvider Provider()
    {
        if (_provider != null) return _provider;
        var keys = Path.Combine(stateDirectory, "keys");
        CheckPath(keys);
        if (Directory.Exists(keys))
            foreach (var key in Directory.EnumerateFiles(keys, "*.xml")) CheckPath(key);
        return _provider = DataProtectionProvider.Create(new DirectoryInfo(keys), options =>
        {
            if (OperatingSystem.IsWindows()) options.ProtectKeysWithDpapi();
        });
    }

    private static byte[]? Read(string path)
    {
        CheckPath(path);
        try { return File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static void Replace(string path, byte[]? expected, byte[]? replacement)
    {
        CheckPath(path);
        if (replacement == null)
        {
            CheckCurrent();
            File.Delete(path);
            return;
        }
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        CheckPath(path);
        var temp = Path.Combine(folder, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) stream.Write(replacement);
            if (expected == null) File.Move(temp, path);
            else
            {
                CheckCurrent();
                File.Replace(temp, path, null);
            }
        }
        finally { File.Delete(temp); }

        void CheckCurrent()
        {
            if (Read(path) is not { } actual || !actual.AsSpan().SequenceEqual(expected))
                throw new AppValidationException(Lang.T("File berubah. Coba lagi.", "The file changed. Try again."));
        }
    }

    internal static void CheckPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            throw new AppValidationException(Lang.T("Gunakan path lokal absolut.", "Use an absolute local path."));
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        foreach (var segment in full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new AppValidationException(Lang.T("Gunakan lokasi tanpa symlink atau junction.", "Use a location without symlinks or junctions."));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { break; }
        }
    }
}
