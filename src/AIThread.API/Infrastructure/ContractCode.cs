using System.Text.RegularExpressions;
using AIThread.Service.Discovery;
using AIThread.Service.Testing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace AIThread.API.Infrastructure;

internal static class ContractCode
{
    internal readonly record struct Key(string Kind, string Name);
    internal sealed record Definition(int Line, string Signature);
    private static Regex Pattern(string value) => new(value, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Unsafe = Pattern(@"(?i)password|passwd|secret|token|credential|privatekey|api[-_.]?key|gh[pousr]_|github_pat_|sk-|[a-z0-9]{36}|\d{7}");
    private static readonly Regex Route = Pattern(@"\A/[a-zA-Z0-9_./{}:*?-]{1,180}\z");
    private static readonly Regex Segment = Pattern(@"\$\{[^{}]{1,80}\}|(?<=/):\w+");
    private static readonly Regex Proto = Pattern(@"\bmessage\s+([A-Z]\w*)\s*\{");
    private static readonly Regex Identifier = Pattern(@"\b[A-Z]\w*\b");
    private static readonly Regex Trivia = Pattern("""(?m)(?:"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'|`(?:\\.|[^`\\])*`)|(?<comment>//[^\n]*|/\*[\s\S]*?\*/|^[ \t]*\#[^\n]*)""");
    private static readonly Regex Spaces = Pattern(@"\s+");

    private static string Code(string text) => Trivia.Replace(text, m => m.Groups["comment"].Success
        ? new string('\n', m.Value.Count(c => c == '\n')) + " " : m.Value);

    internal static Dictionary<Key, Definition> Declarations(string file, string text, CancellationToken ct)
    {
        var result = new Dictionary<Key, Definition>();
        if (text.Length == 0) return result;
        void Add(string kind, string name, int line, string signature = "")
        {
            if (name.Length <= 192 && !Unsafe.IsMatch(name)) result.TryAdd(new(kind, name), new(line, signature));
        }
        void Endpoint(string verb, string path, int line, string signature)
        {
            if (Route.IsMatch(path) && !path.Contains("..") && !path.Contains("//") && !path.Replace("?}", "}").Contains('?'))
                Add("api", verb.ToUpperInvariant() + " " + path, line, signature);
        }
        if (ContractSpec.IsSpec(file))
        {
            foreach (var entry in ContractSpec.Parse(file, text))
            {
                if (entry.Verb == null) Add("dto", entry.Name, entry.Line, entry.Signature);
                else Endpoint(entry.Verb, entry.Name, entry.Line, entry.Signature);
            }
            return result;
        }
        text = Code(text);
        var lines = SourceText.From(text).Lines;
        int Line(int offset) => lines.GetLineFromPosition(offset).LineNumber + 1;
        var cs = file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
        if (cs && (text.Contains("Controller") || ContractPatterns.Model.IsMatch(text)))
        {
            var root = CSharpSyntaxTree.ParseText(text, cancellationToken: ct).GetRoot(ct);
            foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                ct.ThrowIfCancellationRequested();
                if (!ContractPatterns.Model.IsMatch(type.Keyword.Text + " " + type.Identifier.ValueText)) continue;
                // Capture fields, properties, primary constructor and serialization attributes without method bodies or trivia.
                var tokens = type.DescendantTokens(n => n is not (MethodDeclarationSyntax or ConstructorDeclarationSyntax or BlockSyntax or ArrowExpressionClauseSyntax)
                    && (n == type || n is not TypeDeclarationSyntax));
                Add("dto", type.Identifier.ValueText, Line(type.Identifier.SpanStart), string.Join(' ', tokens.Select(t => t.Text)));
            }
            if (text.Contains("Controller"))
            {
                var actions = root.DescendantNodes().OfType<MethodDeclarationSyntax>().ToLookup(m => Line(m.Identifier.SpanStart));
                foreach (var endpoint in AspNetRoutes.Parse(text, file))
                {
                    if (endpoint.Conventional) continue;
                    var action = actions[endpoint.Line].FirstOrDefault(m => endpoint.Handler.EndsWith("." + m.Identifier.ValueText, StringComparison.Ordinal)
                        || m.Identifier.ValueText.EndsWith("Async", StringComparison.Ordinal) && endpoint.Handler.EndsWith("." + m.Identifier.ValueText[..^5], StringComparison.Ordinal))
                        ?? actions[endpoint.Line].FirstOrDefault();
                    var signature = action == null ? "" : string.Join(' ', action.DescendantTokens(n => n is not (BlockSyntax or ArrowExpressionClauseSyntax))
                        .Where(t => !t.IsKind(SyntaxKind.SemicolonToken)).Select(t => t.Text));
                    Endpoint(endpoint.Method, endpoint.Path, endpoint.Line, signature);
                }
            }
        }
        if (!cs)
        {
            foreach (Match match in (file.EndsWith(".proto", StringComparison.OrdinalIgnoreCase) ? Proto : ContractPatterns.Model).Matches(text))
            {
                var end = match.Index + match.Length;
                var depth = match.Value.EndsWith('{') ? 1 : 0;
                while (end < text.Length)
                {
                    var c = text[end++];
                    if (c == '{') depth++;
                    if (c == '}' && --depth <= 0 || depth == 0 && c is ';' or '\n') break;
                }
                Add("dto", match.Groups[1].Value, Line(match.Index), Spaces.Replace(text[match.Index..end], " ").Trim());
            }
        }
        foreach (Match m in ContractPatterns.Mapping.Matches(text))
        {
            var start = m.Index + m.Length;
            var signature = "";
            if (cs)
            {
                var arguments = text.AsSpan(start, Math.Min(512, text.Length - start));
                var end = arguments.IndexOf("=>", StringComparison.Ordinal);
                if (end >= 0 && !arguments[..end].Contains(';')) signature = Spaces.Replace(arguments[..end].ToString(), " ").Trim();
            }
            Endpoint(m.Groups[1].Value, m.Groups[2].Value, Line(m.Index), signature);
        }
        foreach (Match m in ContractPatterns.Topic.Matches(text)) Add("topic", m.Groups[1].Value, Line(m.Index));
        return result;
    }

    internal sealed class References
    {
        private readonly Dictionary<string, List<int>> types = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<int>> topics = new(StringComparer.Ordinal);
        private readonly List<CodeRoute> routes = [];
        private readonly Dictionary<CodeRoute, List<int>> ids = [];

        public References(List<ContractDiff.Change> changes)
        {
            for (var index = 0; index < changes.Count; index++)
            {
                var item = changes[index];
                if (item.Kind == "api")
                {
                    var parts = item.Name.Split(' ', 2);
                    var route = new CodeRoute(parts[0], Segment.Replace(parts[1], "{id}"), "", item.File, item.Line);
                    if (!ids.TryGetValue(route, out var indexes))
                    {
                        routes.Add(route);
                        ids.Add(route, indexes = []);
                    }
                    indexes.Add(index);
                    continue;
                }
                var map = item.Kind == "dto" ? types : topics;
                if (!map.TryGetValue(item.Name, out var list)) map.Add(item.Name, list = []);
                list.Add(index);
            }
        }

        public IEnumerable<(int Change, int Line)> Find(string file, string text)
        {
            if (ContractSpec.IsSpec(file))
            {
                foreach (var entry in ContractSpec.Parse(file, text))
                {
                    if (entry.Verb != null)
                        foreach (var route in AspNetRoutes.Matching(entry.Verb, entry.Name, routes))
                            foreach (var index in ids[route]) yield return (index, entry.Line);
                    else if (types.TryGetValue(entry.Name, out var typeIds))
                        foreach (var id in typeIds) yield return (id, entry.Line);
                }
                yield break;
            }
            text = Code(text);
            var lines = SourceText.From(text).Lines;
            int Line(Match m) => lines.GetLineFromPosition(m.Index).LineNumber + 1;
            if (routes.Count > 0)
                foreach (Match m in ContractPatterns.Call.Matches(text))
                {
                    var path = m.Groups[4].Value;
                    if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        var slash = path.IndexOf('/', path.IndexOf("://", StringComparison.Ordinal) + 3);
                        if (slash < 0) continue;
                        path = path[slash..];
                    }
                    else if (path.StartsWith("${") || path.StartsWith('{')) path = path[(path.IndexOf('}') + 1)..];
                    else if (path.StartsWith("api/", StringComparison.OrdinalIgnoreCase)) path = "/" + path;
                    if (!path.StartsWith('/') || path.StartsWith("//")) continue;
                    var method = ContractPatterns.Method(m, text);
                    foreach (var route in AspNetRoutes.Matching(method, Segment.Replace(path, "{id}"), routes))
                        foreach (var index in ids[route]) yield return (index, Line(m));
                }
            if (topics.Count > 0)
                foreach (Match m in ContractPatterns.Topic.Matches(text))
                    if (topics.TryGetValue(m.Groups[1].Value, out var matched))
                        foreach (var id in matched) yield return (id, Line(m));
            if (types.Count == 0) yield break;
            // A test title, error string, or query parameter containing a DTO name is not a type reference.
            var identifiers = Trivia.Replace(text, m => new string(' ', m.Length));
            foreach (Match m in Identifier.Matches(identifiers))
                if (types.TryGetValue(m.Value, out var typeMatches))
                    foreach (var id in typeMatches) yield return (id, Line(m));
        }
    }
}
