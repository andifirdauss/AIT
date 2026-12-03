using System.Text.RegularExpressions;
using System.Text;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations.Cli;

// Owns one provider entry in oh-my-pi's models.yml, between two comment markers, leaving every other line as the
// user wrote it. When the file has no top-level "providers:" key the block carries that key itself, so removing the
// block never leaves an empty "providers:" behind (omp rejects the whole file then). Only block-style YAML is
// handled: a flow-style "providers: {...}" or the user's own entry with the same provider id is refused.
public static partial class YamlProviderBlock
{
    public const string Begin = ManagedTextBlock.Begin;
    public const string End = ManagedTextBlock.End;

    // providerLines: the provider entry relative to its own indentation, e.g. ["aithread:", "  baseUrl: \"...\""].
    public static string Apply(string? content, string providerId, IReadOnlyList<string> providerLines)
    {
        var lines = Lines(content ?? string.Empty);
        RemoveManaged(lines, providerId);
        var newLine = NewLine(content);
        CheckConflict(lines, providerId);

        var providers = lines.FindIndex(l => ProvidersKey().IsMatch(l));
        if (providers < 0)
        {
            var block = new List<string> { Begin, "providers:" };
            block.AddRange(providerLines.Select(l => "  " + l));
            block.Add(End);
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add(string.Empty);
            lines.AddRange(block);
        }
        else
        {
            var indent = ChildIndent(lines, providers) ?? "  ";
            var block = new List<string> { Begin };
            block.AddRange(providerLines.Select(l => indent + l));
            block.Add(End);
            lines.InsertRange(providers + 1, block);
        }

        return string.Join(newLine, lines) + newLine;
    }

    public static string Remove(string content, string providerId)
    {
        var lines = Lines(content);
        if (!RemoveManaged(lines, providerId)) return content;
        var newLine = NewLine(content);
        return lines.Count == 0 ? string.Empty : string.Join(newLine, lines) + newLine;
    }

    private static void CheckConflict(List<string> lines, string providerId)
    {
        var providers = lines.FindIndex(l => ProvidersKey().IsMatch(l));
        if (providers < 0)
        {
            if (lines.Any(l => InlineProviders().IsMatch(l)))
                throw new AppValidationException(Lang.T("models.yml memakai bentuk \"providers: { ... }\" dalam satu baris. Ubah ke bentuk blok (satu provider per baris) dulu.", "models.yml uses the one-line form \"providers: { ... }\". Change it to the block form (one provider per line) first."));
            return;
        }

        var indent = ChildIndent(lines, providers);
        if (indent is null) return;
        for (var i = providers + 1; i < lines.Count; i++)
        {
            if (IsTrivia(lines[i])) continue;
            var entry = lines[i].AsSpan().TrimStart();
            var depth = lines[i].Length - entry.Length;
            if (depth == 0) break;
            if (depth == indent.Length && IsKey(entry, providerId))
                throw new AppValidationException(Lang.T($"models.yml sudah punya provider \"{providerId}\" buatan Anda. Hapus atau ganti namanya dulu.", $"models.yml already has a provider \"{providerId}\" made by you. Delete or rename it first."));
        }
    }

    // Markers can wrap sibling providers added later. Own only AIT (or its former id), not the whole region.
    public static IReadOnlyList<string>? Managed(string content, string providerId)
    {
        var lines = Lines(content);
        return FindManagedEntry(lines, providerId, out _) is { } entry
            ? lines.GetRange(entry.Start, entry.Last - entry.Start + 1)
            : null;
    }

    private static bool RemoveManaged(List<string> lines, string providerId)
    {
        if (FindManagedEntry(lines, providerId, out var hasMarkers) is not { } entry)
        {
            if (hasMarkers)
                throw new AppValidationException(Lang.T("Blok AIT di konfigurasi OMP tidak lengkap atau ambigu. Periksa penanda dan entri AIT; file tidak diubah.", "The AIT block in the OMP configuration is incomplete or ambiguous. Check the markers and the AIT entry; the file was not changed."));
            return false;
        }

        var wasAtEnd = entry.End == lines.Count - 1;
        lines.RemoveAt(entry.End);
        lines.RemoveRange(entry.Start, entry.Last - entry.Start + 1);
        if (entry.Providers > entry.Begin && ChildIndent(lines, entry.Providers) is null)
            lines.RemoveAt(entry.Providers);
        lines.RemoveAt(entry.Begin);
        // Drop the separator Apply added before a standalone block, but only if nothing followed it.
        if (wasAtEnd && entry.Providers > entry.Begin && entry.Begin == lines.Count && entry.Begin > 0
            && string.IsNullOrWhiteSpace(lines[^1])) lines.RemoveAt(lines.Count - 1);
        return true;
    }

    private static (int Begin, int End, int Providers, int Start, int Last)? FindManagedEntry(
        List<string> lines, string providerId, out bool hasMarkers)
    {
        var begin = lines.FindIndex(l => IsMarker(l, Begin));
        var end = lines.FindIndex(l => IsMarker(l, End));
        hasMarkers = begin >= 0 || end >= 0;
        if (begin < 0 || end <= begin || begin != lines.FindLastIndex(l => IsMarker(l, Begin))
            || end != lines.FindLastIndex(l => IsMarker(l, End))) return null;

        var providers = lines.FindIndex(l => ProvidersKey().IsMatch(l));
        if (providers < 0 || providers >= end || ChildIndent(lines, providers) is not { } indent) return null;

        var start = -1;
        var last = -1;
        var inEntry = false;
        for (var i = providers + 1; i < lines.Count; i++)
        {
            if (IsTrivia(lines[i])) continue;
            var entry = lines[i].AsSpan().TrimStart();
            var depth = lines[i].Length - entry.Length;
            if (depth == 0) break;
            if (depth == indent.Length)
            {
                inEntry = i > begin && i < end && (IsKey(entry, providerId) || IsKey(entry, "aithread"));
                if (inEntry)
                {
                    if (start >= 0) return null;
                    start = i;
                }
            }
            if (inEntry) last = i;
        }
        return start >= 0 && last < end ? (begin, end, providers, start, last) : null;
    }

    private static bool IsTrivia(string line) => string.IsNullOrWhiteSpace(line) || line.AsSpan().TrimStart().StartsWith("#", StringComparison.Ordinal);

    private static bool IsMarker(string line, string marker) => line.AsSpan().Trim().Equals(marker, StringComparison.OrdinalIgnoreCase);

    private static bool IsKey(ReadOnlySpan<char> line, string key)
    {
        var colon = line.IndexOf(':');
        if (colon < 0 || (colon + 1 < line.Length && !char.IsWhiteSpace(line[colon + 1]))) return false;
        var name = line[..colon].TrimEnd();
        if (name.Length >= 2 && (name[0] is '\'' or '"') && name[^1] == name[0]) name = name[1..^1];
        return name.SequenceEqual(key);
    }

    // Double-quoted YAML scalar; valid for any value. Also a valid TOML basic string (same escapes).
    public static string Quote(string value)
    {
        var builder = new StringBuilder("\"");
        foreach (var c in value)
        {
            builder.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => c.ToString()
            });
        }
        return builder.Append('"').ToString();
    }

    // Indentation of the first entry under "providers:", or null when it has none yet.
    private static string? ChildIndent(List<string> lines, int providers)
    {
        for (var i = providers + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (IsTrivia(line)) continue;
            if (!char.IsWhiteSpace(line[0])) return null;
            return line[..(line.Length - line.TrimStart().Length)];
        }
        return null;
    }

    private static List<string> Lines(string content) => ManagedTextBlock.Lines(content);

    private static string NewLine(string? content) => ManagedTextBlock.NewLine(content);

    [GeneratedRegex("^(?:providers|'providers'|\"providers\")\\s*:\\s*(#.*)?$")]
    private static partial Regex ProvidersKey();

    [GeneratedRegex("^(?:providers|'providers'|\"providers\")\\s*:(?:\\s|$)")]
    private static partial Regex InlineProviders();
}
