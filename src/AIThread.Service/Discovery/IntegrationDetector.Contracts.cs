using System.Text.RegularExpressions;
using AIThread.Service.Testing;
using static AIThread.Service.Discovery.ContractPatterns;

namespace AIThread.Service.Discovery;

public static partial class IntegrationDetector
{
    private sealed partial class Scan
    {
        private static readonly Regex Namespace = Pattern(@"^\s*(?:namespace|package)\s+([\w.]+)");
        private static readonly Regex Dto = Pattern(@"\b[A-Z]\w*(?:Dto|DTO|Request|Response|Contract|Command|Message)\b", true);
        private static readonly Regex Literal = Pattern("""//[^\r\n]*|/\*[\s\S]*?(?:\*/|\z)|"{3}[\s\S]*?"{3}|"(?:\\.|[^"\\\r\n])*"|'(?:\\.|[^'\\\r\n])*'|`(?:\\.|[^`\\])*`""");
        private static readonly Regex ProtoType = Pattern(@"\b(service|message)\s+(\w+)\s*\{");
        private static readonly Regex VerbOnly = Pattern(@"^(?:get|post|put|delete|patch|head|options)$");
        private static readonly Regex YamlPath = Pattern("""^\s*['"]?(/[^\s'"#]{1,180}?)['"]?\s*:\s*(?:#.*)?$""");
        private static readonly Regex YamlVerb = Pattern(@"^\s*(get|post|put|delete|patch|head|options)\s*:");
        private static readonly Regex RoutePath = Pattern(@"\A/[a-z0-9_.{}:*/-]{1,180}\z");
        private static readonly Regex Version = Pattern(@"^(?:api|v\d+(?:\.\d+)?|rest|services?)$");
        private static readonly Regex Parameter = Pattern(@"\$?\{[^{}]{1,64}\}|^:\w+$|^\d+$");

        private void Source(string file, string text)
        {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is ".cs" or ".js" or ".ts" or ".jsx" or ".tsx" or ".mjs" or ".vue") httpSources.Add((file, text));
            // Exclude examples in strings/comments without changing offsets into the original source.
            var literals = Literal.Matches(text);
            bool Code(int index)
            {
                int lo = 0, hi = literals.Count;
                while (lo < hi)
                {
                    var mid = (lo + hi) / 2;
                    var match = literals[mid];
                    if (index < match.Index) hi = mid;
                    else if (index >= match.Index + match.Length) lo = mid + 1;
                    else return false;
                }
                return true;
            }
            void Types(int start, int end)
            {
                if (end <= start) return;
                foreach (var token in Dto.EnumerateMatches(text.AsSpan(start, end - start)))
                {
                    var index = start + token.Index;
                    var dto = text.Substring(index, token.Length);
                    if (!Code(index) || !Valid(dto) || dto is "HttpRequest" or "HttpResponse" or "HttpRequestMessage" or "HttpResponseMessage") continue;
                    Provides(dto, file, Line(index), "dto");
                }
            }
            foreach (Match m in Namespace.Matches(text)) if (Code(m.Groups[1].Index)) Identity(m.Groups[1].Value);
            foreach (Match m in Model.Matches(text))
                if (Code(m.Index) && Valid(m.Groups[1].Value)) Provides(m.Groups[1].Value, file, Line(m.Groups[1].Index), "dto");
            var csharp = file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
            if (csharp && text.Contains("Controller"))
                foreach (var r in AspNetRoutes.Parse(text, file))
                    if (!r.Conventional && VerbOnly.IsMatch(r.Method))
                    {
                        Route(r.Method, r.Path, file, r.Line, "route");
                        var start = lineStarts[r.Line - 1];
                        Types(start, StatementEnd(text, start, ['{', ';', '=']));
                    }
            foreach (Match m in Mapping.Matches(text))
            {
                var end = m.Index + m.Length;
                if (!Code(m.Index) || !text.AsSpan(end).TrimStart().StartsWith(",") || csharp && !text.AsSpan(m.Index, m.Groups[1].Index - m.Index).EndsWith("Map")) continue;
                Route(m.Groups[1].Value, m.Groups[2].Value, file, Line(m.Index), "route");
                Types(end, StatementEnd(text, end, ['{', ';', '=']));
            }

            foreach (Match m in Topic.Matches(text))
            {
                var topic = m.Groups[1].Value;
                if (!Code(m.Index) || !Valid(topic)) continue;
                var contract = "topic " + topic;
                Provides(contract, file, Line(m.Index), "topic");
                Hint(topic.Split('.', '-', '_')[0], "topic", file, Line(m.Index), contract);
            }
        }

        private static int StatementEnd(string text, int start, ReadOnlySpan<char> delimiters)
        {
            var span = text.AsSpan(start, Math.Min(text.Length - start, 400));
            var end = span.IndexOfAny(delimiters);
            return start + (end < 0 ? span.Length : end);
        }

        private bool Route(string method, string path, string file, int line, string kind, string? host = null, string? location = null)
        {
            path = path.Split('?', '#')[0].Trim('/');
            if (path.Length > 180 || path.Contains("..") || path.Contains("//")) return false;
            var parts = path.Split('/');
            for (var i = 0; i < parts.Length; i++)
            {
                if (kind == "call" && Parameter.IsMatch(parts[i])) parts[i] = "{id}";
                if (parts[i].Length > 45 || parts[i].Count(char.IsAsciiDigit) > 6 ||
                    Sensitive.IsMatch(parts[i]) && !IgnoreCase.Equals(parts[i], "token")) return false;
            }
            path = "/" + string.Join('/', parts);
            if (path != "/" && !RoutePath.IsMatch(path)) return false;
            var resource = parts.FirstOrDefault(s => Valid(s) && !Version.IsMatch(s) && !Generic.IsMatch(s) &&
                Key(s).Length >= 2 && !Generic.IsMatch(Key(s)));
            var contract = method.ToUpperInvariant() + " " + path;
            if (kind != "call")
            {
                Provides(contract, file, line, kind);
                if (resource != null) Module(resource);
                return true;
            }
            if ((host ?? resource) is not { } name || Key(name).Length < 2 || Generic.IsMatch(Key(name))) return false;
            Hint(name, "http", file, line, contract, evidence: kind, location: location);
            return true;
        }

        private void Proto(string file, string text)
        {
            foreach (Match m in Namespace.Matches(text)) Identity(m.Groups[1].Value);
            foreach (Match m in ProtoType.Matches(text))
            {
                var name = m.Groups[2].Value;
                if (!Valid(name)) continue;
                if (m.Groups[1].Value == "message") Provides(name, file, Line(m.Index), "dto");
                else
                {
                    Provides("grpc " + name, file, Line(m.Index), "spec");
                    Module(name);
                    Hint(name, "grpc", file, Line(m.Index), "grpc " + name, evidence: "spec");
                }
            }
        }

        private void OpenApiYaml(string file, string text)
        {
            using var reader = new StringReader(text);
            string? path = null;
            var schemas = -1;
            var indent = -1;
            var number = 0;
            while (reader.ReadLine() is { } line)
            {
                number++;
                var key = line.TrimStart();
                if (key.Length == 0 || key.StartsWith('#')) continue;
                var depth = line.Length - key.Length;
                if (depth <= schemas) schemas = indent = -1;
                if (key is "schemas:" or "definitions:") { schemas = depth; continue; }
                if (schemas >= 0)
                {
                    if (indent < 0) indent = depth;
                    var colon = key.IndexOf(':');
                    if (depth == indent && colon > 0 && Valid(key[..colon])) Provides(key[..colon], file, number, "spec");
                }
                if (depth == 0) path = null;
                var p = YamlPath.Match(line);
                if (p.Success) path = p.Groups[1].Value;
                else if (path != null && YamlVerb.Match(line) is { Success: true } m) SpecRoute(file, number, m.Groups[1].Value, path);
            }
        }

        private void SpecRoute(string file, int line, string verb, string path) => Route(verb, path, file, line, "spec");
    }
}
