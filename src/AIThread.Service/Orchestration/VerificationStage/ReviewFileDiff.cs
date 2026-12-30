using System.Text;
using AIThread.Service.Business;
using AIThread.Service.Interfaces;
using AIThread.Service.Security;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

internal sealed record ReviewFileSnapshot(string Path, bool Existed, byte[]? Original, string? OriginalHash, string? AfterHash, bool Removed);

internal static class ReviewFileDiff
{
    internal const int MaxFileBytes = 256 * 1024;
    internal const string Unavailable = "Current net diff unavailable";
    private const int ContextLines = 3;
    private const int MaxDiffChars = 4_000;
    private const int MaxDiffLines = 150;
    private const int MaxLineChars = 600;
    private const int MaxDiffCells = 1_000_000;
    private static readonly UTF8Encoding Utf8 = new(false, throwOnInvalidBytes: true);

    internal static async Task<string> ReadAsync(ReviewFileSnapshot snapshot, WorkspaceScope scope, ISecretGuard secrets, CancellationToken cancellationToken)
    {
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!scope.TryNormalize(snapshot.Path, out var fullPath, out _) || scope.IsIgnoredPath(snapshot.Path) ||
            (!IsUnder(scope.Root) && !scope.WritableRoots.Any(IsUnder)) || !ThreadArtifactPaths.CanArchive(scope, fullPath)) return Unavailable;

        try
        {
            var current = await ReadCurrentAsync(fullPath, cancellationToken);
            var currentHash = current is null ? null : FileJournal.Hash(current);
            if (snapshot.Existed ? currentHash is not null && currentHash == snapshot.OriginalHash : current is null)
                return "No net change from before this thread";
            if (current is null ? !snapshot.Removed : snapshot.Removed || currentHash != snapshot.AfterHash)
                return Unavailable + " (the workspace no longer matches the journal)";
            if (snapshot.Existed && snapshot.Original is null)
                return Unavailable + " (original text is missing or too large)";
            if (snapshot.Original is { } bytes && FileJournal.Hash(bytes) != snapshot.OriginalHash)
                return Unavailable + " (the original snapshot could not be verified)";

            // Mask both complete versions before taking excerpts: a diff prefix or clipping can hide a secret's key,
            // enclosing JSON/YAML object, or the rest of a multiline credential from the file-aware masker.
            var before = Mask(snapshot.Original);
            var after = Mask(current);
            return Render(secrets.Redact(snapshot.Path), snapshot.Existed, current is not null, secrets.Redact(before), after);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException or NotSupportedException)
        {
            return Unavailable + " (file is unreadable, too large, or not UTF-8 text)";
        }

        bool IsUnder(string root) => string.Equals(fullPath, root, pathComparison) ||
            fullPath.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, pathComparison);

        string Mask(byte[]? content)
        {
            if (content is null || content.Length == 0) return string.Empty;
            if (content.AsSpan().Contains((byte)0)) throw new DecoderFallbackException();
            var offset = content is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
            var text = TextFileIo.NormalizeNewLines(Utf8.GetString(content, offset, content.Length - offset));
            return secrets.Enabled ? secrets.RedactFile(fullPath, text, scope.Secrets.Keys)
                : SecretRules.Redact(text, SecretRules.IsConfigFile(fullPath), scope.Secrets.Keys, static (_, _) => "[redacted]");
        }
    }

    private static async Task<byte[]?> ReadCurrentAsync(string fullPath, CancellationToken cancellationToken)
    {
        FileStream stream;
        try { stream = File.OpenRead(fullPath); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        await using (stream)
        {
            if (!ThreadArtifactPaths.SingleLink(stream.SafeFileHandle) || stream.Length > MaxFileBytes)
                throw new IOException();
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken);
            if (stream.Length != bytes.Length) throw new IOException();
            return bytes;
        }
    }

    private static string Render(string path, bool existed, bool exists, string before, string after)
    {
        var diff = new StringBuilder("```diff\n--- ").Append(existed ? $"a/{path}" : "/dev/null")
            .Append("\n+++ ").Append(exists ? $"b/{path}" : "/dev/null").Append('\n');
        var lines = 0;
        if (before.Length > 0 && before == after)
            return diff.Append("(only encoding, line endings, or masked content changed)\n```\n").ToString();

        // Preserve final newline and blank-line edits. An existing empty file is distinct from an absent file.
        var oldLines = before.Length == 0 ? Array.Empty<string>() : before.Split('\n');
        var newLines = after.Length == 0 ? Array.Empty<string>() : after.Split('\n');
        var clipped = false;
        if (oldLines.Length == 0 || newLines.Length == 0)
        {
            var adding = oldLines.Length == 0;
            foreach (var line in adding ? newLines : oldLines)
                if (!Append(adding ? '+' : '-', line)) break;
            if (lines == 0) diff.Append("(empty file)\n");
        }
        else
        {
            var first = 0;
            while (first < oldLines.Length && first < newLines.Length && oldLines[first] == newLines[first]) first++;
            var oldEnd = oldLines.Length;
            var newEnd = newLines.Length;
            while (oldEnd > first && newEnd > first && oldLines[oldEnd - 1] == newLines[newEnd - 1]) { oldEnd--; newEnd--; }
            var start = Math.Max(0, first - ContextLines);
            var oldCount = Math.Min(oldLines.Length, oldEnd + ContextLines) - start;
            var newCount = Math.Min(newLines.Length, newEnd + ContextLines) - start;
            if ((long)oldCount * newCount > MaxDiffCells)
                return Unavailable + " (the changed span exceeds the diff budget)";
            // TextDiff trims trailing LF; a sentinel keeps significant empty lines inside these slices.
            const string end = "\0";
            var left = string.Join("\n", oldLines, start, oldCount) + "\n" + end;
            var right = string.Join("\n", newLines, start, newCount) + "\n" + end;
            foreach (var line in TextDiff.Lines(left, right))
            {
                if (line.Text == end) continue;
                if (!Append(line.Kind switch { "del" => '-', "add" => '+', "skip" => '@', _ => ' ' },
                        line.Kind == "skip" ? $"@ {line.Text} unchanged lines @@" : line.Text)) break;
            }
        }
        if (clipped) diff.Append("... (diff excerpt truncated)\n");
        return diff.Append("```\n").ToString();

        bool Append(char prefix, string line)
        {
            if (line.Length > MaxLineChars) line = "(long line omitted)";
            if (lines == MaxDiffLines || diff.Length + line.Length + 2 > MaxDiffChars)
            {
                clipped = true;
                return false;
            }
            lines++;
            diff.Append(prefix).Append(line).Append('\n');
            return true;
        }
    }
}
