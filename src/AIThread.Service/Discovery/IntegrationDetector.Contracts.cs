using System.Text.RegularExpressions;
using AIThread.Service.Testing;
using static AIThread.Service.Discovery.ContractPatterns;

namespace AIThread.Service.Discovery;

public static partial class IntegrationDetector
{
    private sealed partial class Scan
    {
        private readonly HashSet<string> served = new(IgnoreCase);
        private static readonly Regex Namespace = Pattern(@"^\s*(?:namespace|package)\s+([\w.]+)");
        private static readonly Regex NamedClient = Pattern("""\b(?:AddHttpClient|CreateClient|AddGrpcClient)\s*(?:<\s*([\w.]+)\s*(?:,\s*[\w.]+\s*)?>\s*\(|\(\s*(?:nameof\(\s*([\w.]+)\s*\)|["']([\w.-]+)["']))""");
        private static readonly Regex TypedClient = Pattern(@"\bclass\s+(\w+Client)\b[^;]{0,240}?\bHttpClient\b");
        private static readonly Regex Dto = Pattern(@"\b[A-Z]\w*(?:Dto|DTO|Request|Response|Contract|Command|Message)\b", true);
        private static readonly Regex Literal = Pattern("""//[^\r\n]*|/\*[\s\S]*?(?:\*/|\z)|"{3}[\s\S]*?"{3}|"(?:\\.|[^"\\\r\n])*"|'(?:\\.|[^'\\\r\n])*'|`(?:\\.|[^`\\])*`""");
        private static readonly Regex Address = Pattern("""\b(?:baseURL|BaseAddress)\s*[:=]\s*(?:new\s+Uri\s*\(\s*)?['"`](https?://[^\s'"`]{1,300})['"`]""");
        private static readonly Regex ProtoType = Pattern(@"\b(service|message)\s+(\w+)\s*\{");
        private static readonly Regex VerbOnly = Pattern(@"^(?:get|post|put|delete|patch|head|options)$");
        private static readonly Regex OptionMethod = Pattern("""\bmethod["']?\s*:\s*(?:['"](get|post|put|delete|patch|head|options)['"])?""");
        private static readonly Regex YamlPath = Pattern("""^\s*['"]?(/[^\s'"#]{1,180}?)['"]?\s*:\s*(?:#.*)?$""");
        private static readonly Regex YamlVerb = Pattern(@"^\s*(get|post|put|delete|patch|head|options)\s*:");
        private static readonly Regex RoutePath = Pattern(@"\A/[a-z0-9_.{}:*/-]{1,180}\z");
        private static readonly Regex Version = Pattern(@"^(?:api|v\d+(?:\.\d+)?|rest|services?)$");
        private static readonly Regex Parameter = Pattern(@"\$?\{[^{}]{1,64}\}|^:\w+$|^\d+$");
        private static readonly Regex ClientSuffix = Pattern(@"(?:Http|Grpc)?Client$");

        private void Source(string file, string text)
        {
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
            void Types(int start, int end, string? name = null)
            {
                if (end <= start) return;
                foreach (var token in Dto.EnumerateMatches(text.AsSpan(start, end - start)))
                {
                    var index = start + token.Index;
                    var dto = text.Substring(index, token.Length);
                    if (!Code(index) || !Valid(dto) || dto is "HttpRequest" or "HttpResponse" or "HttpRequestMessage" or "HttpResponseMessage") continue;
                    if (name == null) Provides(dto, file, Line(index), "dto");
                    else Hint(name, "http", file, Line(index), dto, evidence: "dto");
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

            string? client = null;
            var ambiguous = false;
            void Client(string? value, int index, string? location = null)
            {
                if (value == null || !Valid(value) || Generic.IsMatch(value)) return;
                if (client != null && !IgnoreCase.Equals(Key(client), Key(value))) ambiguous = true;
                client = value;
                Hint(value, "http", file, Line(index), evidence: "client", location: location);
            }
            foreach (Match m in NamedClient.Matches(text))
            {
                if (!Code(m.Index)) continue;
                var name = m.Groups[3].Success ? m.Groups[3].Value : (m.Groups[1].Success ? m.Groups[1] : m.Groups[2]).Value.Split('.')[^1];
                if (!m.Groups[3].Success && name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1])) name = name[1..];
                Client(ClientSuffix.Replace(name, ""), m.Index);
            }
            if (csharp)
                foreach (Match m in TypedClient.Matches(text))
                    if (Code(m.Index)) Client(ClientSuffix.Replace(m.Groups[1].Value, ""), m.Index);
            string? baseLocation = null;
            var baseLine = 0;
            foreach (Match m in Address.Matches(text))
            {
                if (!Code(m.Index) || !Url(m.Groups[1].Value, out var service, out _, out var place)) continue;
                Client(service ?? (ambiguous ? null : client), m.Index, place);
                baseLocation = baseLine == 0 ? place : null;
                baseLine = Line(m.Index);
            }
            foreach (Match m in Call.Matches(text))
            {
                ct.ThrowIfCancellationRequested();
                if (!Code(m.Index)) continue;
                var method = m.Groups[2].Value;
                if (method.Length == 0)
                {
                    var options = m.Index + m.Length;
                    var stop = StatementEnd(text, options, [')', ';']);
                    var verb = OptionMethod.Match(text, options, stop - options);
                    if (verb.Success && !verb.Groups[1].Success) continue;
                    method = verb.Success ? verb.Groups[1].Value : "GET";
                }
                var url = m.Groups[4].Value;
                string? host = null, location = null;
                if (url.Contains("://"))
                {
                    if (!Url(url, out host, out url, out location)) continue;
                }
                else if (url.StartsWith("${") || url.StartsWith('{')) url = url[(url.IndexOf('}') + 1)..];
                else if (!url.StartsWith('/') && !url.StartsWith("api/", StringComparison.OrdinalIgnoreCase)) continue;
                if (url.StartsWith("//")) continue;
                var name = Route(method, url, file, Line(m.Index), "call", host ?? (ambiguous || location == "external" ? null : client), location);
                if (name == null) continue;
                if (baseLocation != null && client == null && !m.Groups[4].Value.Contains("://"))
                    Hint(name, "http", file, baseLine, evidence: "client", location: baseLocation);
                var end = m.Index + m.Length;
                var generic = m.Groups[3];
                if (generic.Success && Valid(generic.Value))
                    Hint(name, "http", file, Line(generic.Index), generic.Value, evidence: "dto");
                Types(m.Index, StatementEnd(text, end, [';']), name);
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

        private static bool Url(string value, out string? host, out string path, out string? location, bool redirect = false)
        {
            location = null;
            host = null;
            path = "";
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
                || uri.UserInfo.Length != 0 || value.Contains('\\')) return false;
            // Uri.AbsolutePath escapes template braces. Keep the literal path, not the authority or query.
            var authority = value.IndexOf("://", StringComparison.Ordinal);
            if (authority < 0) return false;
            var separator = value.IndexOfAny(['/', '?', '#'], authority + 3);
            if (separator >= 0 && value[separator] == '/') path = value[separator..];
            if (uri.IsLoopback) location = redirect ? "internal" : null;
            else if (uri.HostNameType == UriHostNameType.Dns)
            {
                var labels = uri.Host.TrimEnd('.').Split('.');
                if (labels.Length == 1 || labels[^1] is "internal" or "local" or "localhost" or "lan")
                    host = labels[0];
                else if (labels[^1] is not ("corp" or "home" or "intranet" or "private" or "invalid") &&
                         labels[^1].Length >= 2 && labels[^1].All(char.IsAsciiLetter)) location = "external";
            }
            return true;
        }

        private string? Route(string method, string path, string file, int line, string kind, string? client = null, string? location = null)
        {
            path = path.Split('?', '#')[0].Trim('/');
            if (path.Length is 0 or > 180 || path.Contains("..") || Sensitive.IsMatch(path)) return null;
            var parts = path.Split('/');
            for (var i = 0; i < parts.Length; i++)
            {
                if (kind == "call" && Parameter.IsMatch(parts[i])) parts[i] = "{id}";
                if (parts[i].Length > 45 || parts[i].Count(char.IsDigit) > 6) return null;
            }
            path = "/" + string.Join('/', parts);
            if (!RoutePath.IsMatch(path)) return null;
            var resource = parts.FirstOrDefault(s => !Version.IsMatch(s));
            var contract = method.ToUpperInvariant() + " " + path;
            if (kind != "call")
            {
                Provides(contract, file, line, kind);
                if (kind == "route" && served.Count < 2000) served.Add(contract);
                if (resource != null) Module(resource);
            }
            var name = client ?? resource;
            if (kind != "route" && name != null)
                Hint(name, kind == "spec" ? "openapi" : "http", file, line, contract, evidence: kind, location: location);
            return name;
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
