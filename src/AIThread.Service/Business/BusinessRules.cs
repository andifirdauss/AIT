using System.Text.RegularExpressions;
using AIThread.Common.DTOs;
using AIThread.Service.UnitTests;
using AIThread.Service.Workspace.Structure;
using Markdig;
using Markdig.Syntax;

namespace AIThread.Service.Business;

// The BR number is the durable identity, not the list position or a hash of the mutable description.
internal static class BusinessRules
{
    internal sealed record Rule(string Id, string Text, bool Duplicate = false);

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking;
    private const string Id = @"BR-(?:[a-z0-9]+-)*[0-9]+";
    private static readonly Regex Start = new(@"^(?:\d+[.)]\s+|[-*+]\s+)?[*_`\[]*(?<id>" + Id + @")[*_`\]]*(?:\s*[:.–—]\s*|\s*-\s+|\s+)(?<text>.+)$", Options);
    private static readonly Regex RuleId = new(@"\b" + Id + @"\b", Options);
    private static readonly Regex TestId = new(@"\bUT-[0-9]{1,7}\b", Options);
    private static readonly Regex Inline = new(@"`([^`\r\n]+)`", RegexOptions.NonBacktracking);
    private static readonly Regex Symbol = new(@"^[a-z_][a-z0-9_]*(?:\.[a-z_][a-z0-9_]*)*$", Options);
    private static readonly Regex Endpoint = new(@"^(?:GET|POST|PUT|DELETE|PATCH|HEAD|OPTIONS) +/\S*$", Options);
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePreciseSourceLocation().Build();

    public static Dictionary<string, Rule> Parse(string markdown)
    {
        var result = new Dictionary<string, Rule>(StringComparer.OrdinalIgnoreCase);
        if (!markdown.Contains("BR-", StringComparison.OrdinalIgnoreCase)) return result;
        // Paragraphs include list items, but not fenced code, indented examples or HTML comments.
        foreach (var paragraph in Markdown.Parse(markdown, Pipeline).Descendants<ParagraphBlock>())
        {
            var span = paragraph.Span;
            if (!markdown.AsSpan(span.Start, span.End - span.Start + 1).Contains("BR-", StringComparison.OrdinalIgnoreCase)) continue;
            var lines = markdown[span.Start..(span.End + 1)].Split('\n', StringSplitOptions.TrimEntries);
            for (var i = 0; i < lines.Length; i++)
            {
                var match = Start.Match(lines[i]);
                if (!match.Success) continue;
                var id = match.Groups["id"].Value.ToUpperInvariant();
                var text = match.Groups["text"].Value.TrimStart(' ', ':', '-', '–', '—');
                if (id.Length > 80 || text.Length == 0 || !text.Any(char.IsLetterOrDigit)) continue;
                if (result.TryGetValue(id, out var existing))
                {
                    // A conflict is not a union of two different statements' evidence.
                    result[id] = existing with { Duplicate = true };
                    continue;
                }
                // Soft-wrapped text and annotations belong to this paragraph, never the following list item.
                var start = i;
                while (i + 1 < lines.Length && !lines[i + 1].Contains("BR-", StringComparison.OrdinalIgnoreCase)) i++;
                if (i > start)
                {
                    lines[start] = text;
                    text = string.Join(" ", lines, start, i - start + 1);
                }
                result[id] = new Rule(id, text);
            }
        }
        return result;
    }

    // Reject partial ids (BR-TO-01-old, UT-0001-extra) rather than borrowing their evidence.
    private static bool Whole(string text, Match match) =>
        (match.Index == 0 || text[match.Index - 1] != '-') &&
        (match.Index + match.Length == text.Length || text[match.Index + match.Length] != '-');

    public static IEnumerable<string> Ids(string text) => RuleId.Matches(text).Where(m => Whole(text, m)).Select(m => m.Value);

    public static IEnumerable<string> Tests(string text) => TestId.Matches(text).Where(m => Whole(text, m))
        .Select(m => UnitTestText.ParseNumber(m.Value)).OfType<string>().Distinct();

    public static IEnumerable<BusinessRuleLinkDto> Links(string text)
    {
        foreach (Match match in Inline.Matches(text))
        {
            var raw = match.Groups[1].Value.Trim();
            var separator = raw.IndexOf(':');
            var kind = separator < 0 ? "" : raw[..separator].Trim().ToLowerInvariant();
            var value = raw[(separator + 1)..].Trim();
            if (Endpoint.IsMatch(raw)) (kind, value) = ("endpoint", raw);
            if (kind is "" && value.EndsWith("()", StringComparison.Ordinal)) kind = "function";
            if (kind is "" && OutlineLanguages.Of(value) is not null) kind = "file";
            if (kind == "function" && value.EndsWith("()", StringComparison.Ordinal)) value = value[..^2];
            if (kind == "file") value = value.Replace('\\', '/');
            if (value.Length is 0 or > 400) continue;
            if (kind switch
            {
                "file" => !value.Contains(':') && !value.Split('/').Any(part => part is "" or "." or ".."),
                "function" or "table" or "column" => Symbol.IsMatch(value),
                "endpoint" => Endpoint.IsMatch(value) || value.StartsWith('/'),
                _ => false
            }) yield return new BusinessRuleLinkDto(kind, value);
        }
    }

    // No guessed URL-to-handler or table-to-property links. Even a qualified name can be overloaded.
    public static BusinessRuleLinkDto Resolve(BusinessRuleLinkDto link, StructureSnapshot snapshot, HashSet<string> files)
    {
        if (link.Kind == "file" && snapshot.Files.TryGetValue(link.Value, out var file))
            return link with { Path = file.Path };
        if (link.Kind != "function") return link;
        var name = link.Value[(link.Value.LastIndexOf('.') + 1)..];
        var hits = snapshot.Symbols.Callables(name).Where(c =>
            (files.Count == 0 || files.Contains(c.Path)) && (c.Symbol == link.Value || c.Symbol.EndsWith("." + link.Value, StringComparison.Ordinal)))
            .Where(c => snapshot.Files[c.Path].Outline is { } outline &&
                (outline.Functions.Any(m => m.Line == c.Line && m.Name == name) ||
                 outline.Types.Any(t => $"{t.Name}.{name}" == c.Symbol && t.Members.Any(m =>
                     m.Line == c.Line && m.Name == name && m.Kind is "method" or "constructor" or "function"))))
            .Take(2).ToArray();
        return hits.Length == 1 ? link with { Path = hits[0].Path, Line = hits[0].Line } : link;
    }
}
