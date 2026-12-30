using System.Security.Cryptography;
using System.Text.Json;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.UI.Hosting.Agent;

// Receipts and backups live outside the CLI's extension directories. File names in a receipt never
// authorize paths: restoration can only address slots in this installer's local bundle definition.
internal sealed class AdapterStore
{
    internal sealed record Receipt(int Schema, string Cli, string Version, string Variant,
        Dictionary<string, string?> Hashes, string? Backup, bool Paused = false);
    private sealed record Backup(Receipt? Prior, Dictionary<string, byte[]?> Changes);

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private readonly string _directory;
    private readonly string _receipt;
    private readonly Dictionary<string, string> _paths;
    private readonly byte[]? _original;
    internal Dictionary<string, byte[]?> Files { get; }
    internal Receipt? Installed { get; }
    internal bool Invalid => _original is not null && Installed is null;

    internal AdapterStore(string aitHome, string cli, Dictionary<string, string> paths)
    {
        _paths = paths;
        var location = Hash(JsonSerializer.SerializeToUtf8Bytes(paths));
        _directory = Path.Combine(aitHome, "agent", "adapters", cli, location[..16]);
        _receipt = Path.Combine(_directory, "installed.json");
        _original = Read(_receipt);
        Files = paths.ToDictionary(p => p.Key, p => Read(p.Value));
        if (_original is null) return;
        try
        {
            var state = JsonSerializer.Deserialize<Receipt>(_original);
            if (state is { Schema: 1, Hashes: not null } && state.Cli == cli && Version.TryParse(state.Version, out _)
                && state.Hashes.Count == paths.Count && paths.Keys.All(state.Hashes.ContainsKey)
                && state.Hashes.Values.All(h => h is null || IsHash(h)) && (state.Backup is null || IsHash(state.Backup))
                && (cli == "omp" ? state.Variant == "omp" : state.Variant is "v1" or "v2")
                && (state.Paused || state.Hashes.All(p => (p.Value is not null) == (p.Key switch
                {
                    "legacy" => false,
                    "bridge" or "tui" or "progress" => state.Variant != "v1",
                    _ => true
                }))))
                Installed = state;
        }
        catch (JsonException) { /* An unreadable receipt is not proof of ownership. */ }
    }

    private static bool IsHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);
    internal string? BackupPath => PathForBackup(Installed?.Backup);
    internal string? PathForBackup(string? id) => id is null ? null : Path.Combine(_directory, id + ".json");

    // All three shared-skill CLIs and omp share gate.mjs. Serialize their writes across processes.
    internal static FileStream Lock(string aitHome)
    {
        var path = Path.Combine(aitHome, "agent", "install.lock");
        CheckPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return File.Open(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    internal bool HasValidBackup() => BackupPath is { } path && Read(path) is { } bytes && Hash(bytes) == Installed!.Backup;

    internal (Dictionary<string, byte[]?> Files, Receipt? Prior) Restore()
    {
        if (BackupPath is not { } path || Read(path) is not { } bytes || Hash(bytes) != Installed!.Backup)
            throw new AppValidationException(Lang.T("Cadangan tidak ada atau berubah. Periksa dengan `aithread doctor`.",
                "Backup missing or changed. Check `aithread doctor`."));
        var backup = JsonSerializer.Deserialize<Backup>(bytes);
        if (backup is not { Changes.Count: > 0 } || !backup.Changes.Keys.All(_paths.ContainsKey))
            throw new AppValidationException(Lang.T("Format cadangan tidak valid.", "Invalid backup format."));
        var restored = new Dictionary<string, byte[]?>(Files);
        foreach (var (key, value) in backup.Changes) restored[key] = value;
        return (restored, backup.Prior);
    }

    internal static Dictionary<string, string?> Hashes(Dictionary<string, byte[]?> files) =>
        files.ToDictionary(p => p.Key, p => p.Value is null ? null : Hash(p.Value));

    // A backup contains the exact bytes of changed files, including null for a newly-created file.
    // Verify all writes before publishing the new receipt, which is the transaction's last mutation.
    internal string? Commit(Dictionary<string, byte[]?> next, Receipt? receipt)
    {
        var changes = Files.Where(p => !Equal(p.Value, next[p.Key])).ToDictionary();
        var backup = receipt?.Backup;
        if (changes.Count > 0 && (_original is not null || changes.Values.Any(v => v is not null)))
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Backup(Installed, changes));
            backup = Hash(bytes);
            var path = Path.Combine(_directory, backup + ".json");
            if (Read(path) is null) Replace(path, null, bytes);
            Verify(path, bytes);
        }
        var metadata = receipt is null ? null : JsonSerializer.SerializeToUtf8Bytes(receipt with { Backup = backup });
        if (changes.Count == 0 && Equal(_original, metadata)) return backup;

        var applied = new Stack<string>();
        try
        {
            foreach (var (key, original) in changes)
            {
                Replace(_paths[key], original, next[key]);
                applied.Push(key);
            }
            foreach (var (key, value) in next) Verify(_paths[key], value);
            if (!Equal(_original, metadata)) Replace(_receipt, _original, metadata);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or AppValidationException)
        {
            var incomplete = false;
            foreach (var key in applied)
            {
                try { Replace(_paths[key], next[key], Files[key]); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AppValidationException) { incomplete = true; }
            }
            if (incomplete)
                throw new IOException(Lang.T($"Pemulihan belum lengkap. Periksa {_directory} dan jalankan `aithread doctor`.",
                    $"Rollback incomplete. Check {_directory} and run `aithread doctor`."), error);
            throw;
        }
        return backup;
    }

    private static bool Equal(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

    private static void Verify(string path, byte[]? expected)
    {
        if (!Equal(Read(path), expected)) throw new IOException(Lang.T(
            $"File berubah saat pembaruan: {path}.", $"File changed during update: {path}."));
    }

    private static byte[]? Read(string path)
    {
        CheckPath(path);
        try
        {
            // Refuse arbitrary oversized user files rather than allocating or archiving them at startup.
            if (new FileInfo(path).Length > (path.EndsWith(".json", StringComparison.Ordinal) ? 16 : 1) * 1024 * 1024)
                throw new AppValidationException(Lang.T($"File terlalu besar: {path}.", $"File too large: {path}."));
            return File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static void Replace(string path, byte[]? expected, byte[]? next)
    {
        CheckPath(path);
        if (next is null)
        {
            Verify(path, expected);
            File.Delete(path);
            return;
        }
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, Path.GetRandomFileName() + ".tmp");
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) stream.Write(next);
            if (expected is null) File.Move(temp, path);
            else
            {
                Verify(path, expected);
                File.Replace(temp, path, null);
            }
        }
        finally { File.Delete(temp); }
    }

    private static void CheckPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            throw new AppValidationException(Lang.T("Gunakan path lokal absolut.", "Use an absolute local path."));
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new AppValidationException(Lang.T($"Periksa tautan: {current}.", $"Check the link: {current}."));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        }
    }
}
