using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIThread.API.Infrastructure;

// Only named OpenAPI documents, never arbitrary JSON/YAML settings. Signatures stay in memory.
internal static class ContractSpec
{
    internal sealed record Entry(string? Verb, string Name, int Line, string Signature);
    private static readonly Regex Key = new("""^([ ]*)["']?([^"'\s#]+?)["']?\s*:\s*(.*)$""", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    internal static bool IsSpec(string file)
    {
        var name = Path.GetFileName(file);
        return Path.GetExtension(name).ToLowerInvariant() is ".json" or ".yaml" or ".yml"
            && (name.Contains("openapi", StringComparison.OrdinalIgnoreCase) || name.Contains("swagger", StringComparison.OrdinalIgnoreCase));
    }

    internal static List<Entry> Parse(string file, string text) => file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        ? Json(Encoding.UTF8.GetBytes(text)) : Yaml(text);

    private static Entry? Header(List<string> path, int line)
    {
        if (path is ["paths", var route, "get" or "post" or "put" or "delete" or "patch" or "head" or "options"])
            return new(path[2].ToUpperInvariant(), route, line, "");
        if (path is ["components", "schemas", _] or ["definitions", _])
        {
            var name = path[^1];
            if (name.Length is >= 2 and <= 80 && char.IsAsciiLetterUpper(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                return new(null, name, line, "");
        }
        return null;
    }

    private static List<Entry> Json(byte[] data)
    {
        var reader = new Utf8JsonReader(data, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var result = new List<Entry>();
        var path = new List<string>();
        int line = 1, offset = 0;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            if (path.Count >= reader.CurrentDepth) path.RemoveRange(reader.CurrentDepth - 1, path.Count - reader.CurrentDepth + 1);
            if (path.Count != reader.CurrentDepth - 1) continue;
            path.Add(reader.GetString()!);
            var at = (int)reader.TokenStartIndex;
            line += data.AsSpan(offset, at - offset).Count((byte)'\n');
            offset = at;
            if (Header(path, line) is not { } header) continue;
            using var value = JsonDocument.ParseValue(ref reader);
            result.Add(header with { Signature = JsonSerializer.Serialize(value.RootElement) });
        }
        return result;
    }

    private static List<Entry> Yaml(string text)
    {
        var path = new List<string>();
        var depths = new Stack<int>();
        var result = new List<Entry>();
        var signature = new StringBuilder();
        Entry? pending = null;
        var indent = 0;
        var line = 0;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            line++;
            var value = raw.TrimStart();
            if (value.Length == 0 || value.StartsWith('#')) continue;
            var depth = raw.Length - value.Length;
            if (pending != null)
            {
                if (depth > indent) { signature.AppendLine(raw.TrimEnd()); continue; }
                result.Add(pending with { Signature = signature.ToString() });
                signature.Clear();
                pending = null;
            }
            var match = Key.Match(raw);
            if (!match.Success) continue;
            while (depths.Count > 0 && depths.Peek() >= depth) { depths.Pop(); path.RemoveAt(path.Count - 1); }
            depths.Push(depth);
            path.Add(match.Groups[2].Value);
            if (Header(path, line) is not { } header) continue;
            indent = depth;
            pending = header;
            signature.AppendLine(match.Groups[3].Value);
        }
        if (pending != null) result.Add(pending with { Signature = signature.ToString() });
        return result;
    }
}
