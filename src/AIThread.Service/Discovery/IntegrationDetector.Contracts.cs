using System.Text.Json;
using System.Text.RegularExpressions;
using AIThread.Service.Testing;

namespace AIThread.Service.Discovery;

public static partial class IntegrationDetector
{
    private sealed partial class Scan
    {
        private readonly HashSet<string> served = new(IgnoreCase);
        private static readonly Regex Namespace = Pattern(@"^\s*(?:namespace|package)\s+([\w.]+)");
        private static readonly Regex Model = Pattern(@"\b(?:class|record(?:\s+struct)?|interface|type|struct)\s+([A-Z]\w*(?:Dto|DTO|Request|Response|Contract|Event|Command|Message))\b", true);
        private static readonly Regex Mapping = Pattern("""\b(?:app|router|routes|server|endpoints|group)\s*\.\s*(?:Map)?(get|post|put|delete|patch|head|options)\s*\(\s*['"`](/[^'"`\s]{1,180})['"`]""");
        private static readonly Regex NamedClient = Pattern("""\b(?:AddHttpClient|CreateClient|AddGrpcClient)\s*(?:<\s*([\w.]+)|\(\s*["']([\w.-]+)["'])""");
        private static readonly Regex Address = Pattern("""\b(?:baseURL|BaseAddress)\s*[:=]\s*(?:new\s+Uri\s*\(\s*)?['"`](https?://[^\s'"`]{1,300})['"`]""");
        private static readonly Regex Call = Pattern("""\b(?:(fetch|axios)|(?:axios|http|\w*client)\s*\.\s*(get|post|put|delete|patch|head|options)(?:FromJson|AsJson|String|ByteArray|Stream)?(?:Async)?)\s*(?:<([\w.]+)>)?\s*\(\s*\$?['"`]([^'"`\s]{1,400})['"`]""");
        private static readonly Regex Verb = Pattern("""\bmethod\s*:\s*['"](get|post|put|patch|delete|head|options)['"]""");
        private static readonly Regex Topic = Pattern("""\b(?:topic|queue|routingKey|exchange|subscribe|publish|produce(?:Async)?|queueDeclare(?:Async)?|receiveEndpoint|sendToQueue)\s*(?:\(\s*(?:queue\s*:\s*)?|[:=]\s*)['"]([a-z][\w.-]{1,80})['"]""");
        private static readonly Regex ProtoType = Pattern(@"\b(service|message)\s+(\w+)\s*\{");
        private static readonly Regex VerbOnly = Pattern(@"^(?:get|post|put|delete|patch|head|options)$");
        private static readonly Regex YamlPath = Pattern("""^\s*['"]?(/[^\s'"#]{1,180}?)['"]?\s*:\s*(?:#.*)?$""");
        private static readonly Regex YamlVerb = Pattern(@"^\s*(get|post|put|delete|patch|head|options)\s*:");
        private static readonly Regex RoutePath = Pattern(@"\A/[a-z0-9_.{}:*/-]{1,180}\z");
        private static readonly Regex Version = Pattern(@"^(?:api|v\d+(?:\.\d+)?|rest|services?)$");
        private static readonly Regex Parameter = Pattern(@"\$?\{[^{}]{1,64}\}|^:\w+$|^\d+$");
        private static readonly Regex ClientSuffix = Pattern(@"(?:Http|Grpc)?Client$");

        private void Source(string file, string text)
        {
            foreach (Match m in Namespace.Matches(text)) Identity(m.Groups[1].Value);
            foreach (Match m in Model.Matches(text))
                if (Valid(m.Groups[1].Value)) Provides(m.Groups[1].Value);
            if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && text.Contains("Controller"))
                foreach (var r in AspNetRoutes.Parse(text, file))
                    if (!r.Conventional && VerbOnly.IsMatch(r.Method)) Route(r.Method, r.Path);
            foreach (Match m in Mapping.Matches(text)) Route(m.Groups[1].Value, m.Groups[2].Value);

            string? client = null;
            var ambiguous = false;
            void Client(string? value)
            {
                if (value == null || !Valid(value) || Generic.IsMatch(value)) return;
                if (client != null && !IgnoreCase.Equals(Key(client), Key(value))) ambiguous = true;
                client = value;
                Hint(value, "http", file);
            }
            foreach (Match m in NamedClient.Matches(text))
            {
                var name = m.Groups[1].Success ? m.Groups[1].Value.Split('.')[^1] : m.Groups[2].Value;
                if (name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1])) name = name[1..];
                Client(ClientSuffix.Replace(name, ""));
            }
            foreach (Match m in Address.Matches(text))
                if (Url(m.Groups[1].Value, out var host, out _)) Client(host);
            foreach (Match m in Call.Matches(text))
            {
                ct.ThrowIfCancellationRequested();
                var method = m.Groups[2].Value;
                if (method.Length == 0)
                {
                    var start = m.Index + m.Length;
                    var options = text.AsSpan(start, Math.Min(250, text.Length - start));
                    var end = options.IndexOfAny(')', ';');
                    var verb = Verb.Match((end >= 0 ? options[..end] : options).ToString());
                    method = verb.Success ? verb.Groups[1].Value : "GET";
                }
                var url = m.Groups[4].Value;
                string? host = null;
                if (url.Contains("://"))
                {
                    if (!Url(url, out host, out url)) continue;
                }
                else if (url.StartsWith("${") || url.StartsWith('{')) url = url[(url.IndexOf('}') + 1)..];
                else if (!url.StartsWith('/') && !url.StartsWith("api/", StringComparison.OrdinalIgnoreCase)) continue;
                if (url.StartsWith("//")) continue;
                Route(method, url, file, host ?? (ambiguous ? null : client), m.Groups[3].Value);
            }
            foreach (Match m in Topic.Matches(text))
            {
                var topic = m.Groups[1].Value;
                if (!Valid(topic)) continue;
                var contract = "topic " + topic;
                Provides(contract);
                Hint(topic.Split('.', '-', '_')[0], "topic", file, contract);
            }
        }

        // Only local service labels, never a URL, credentials, port, query, or domain.
        private static bool Url(string value, out string? host, out string path)
        {
            host = null;
            path = "";
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
                || uri.UserInfo.Length != 0 || value.Contains('\\')) return false;
            // Uri.AbsolutePath escapes template braces. Keep the literal path, not the authority or query.
            var authority = value.IndexOf("://", StringComparison.Ordinal);
            if (authority < 0) return false;
            var separator = value.IndexOfAny(['/', '?', '#'], authority + 3);
            if (separator >= 0 && value[separator] == '/') path = value[separator..];
            if (!uri.IsLoopback && uri.HostNameType == UriHostNameType.Dns)
            {
                var labels = uri.Host.Split('.');
                if (labels.Length == 1 || labels[^1] is "internal" or "local" or "localhost") host = labels[0];
            }
            return true;
        }

        private void Route(string method, string path, string? file = null, string? client = null, string? dto = null, bool spec = false)
        {
            path = path.Split('?', '#')[0].Trim('/');
            if (path.Length is 0 or > 180 || path.Contains("..") || Sensitive.IsMatch(path)) return;
            var parts = path.Split('/');
            for (var i = 0; i < parts.Length; i++)
            {
                if (file != null && !spec && Parameter.IsMatch(parts[i])) parts[i] = "{id}";
                if (parts[i].Length > 45 || parts[i].Count(char.IsDigit) > 6) return;
            }
            path = "/" + string.Join('/', parts);
            if (!RoutePath.IsMatch(path)) return;
            var resource = parts.FirstOrDefault(s => !Version.IsMatch(s));
            var contract = method.ToUpperInvariant() + " " + path;
            if (file == null || spec)
            {
                Provides(contract);
                if (!spec && served.Count < 2000) served.Add(contract);
                if (resource != null) Module(resource);
            }
            if (file != null && (client ?? resource) is { } name)
            {
                Hint(name, spec ? "openapi" : "http", file, contract);
                if (dto != null && Valid(dto)) Hint(name, "http", file, dto);
            }
        }

        private void Proto(string file, string text)
        {
            foreach (Match m in Namespace.Matches(text)) Identity(m.Groups[1].Value);
            foreach (Match m in ProtoType.Matches(text))
            {
                var name = m.Groups[2].Value;
                if (!Valid(name)) continue;
                if (m.Groups[1].Value == "message") Provides(name);
                else
                {
                    Provides("grpc " + name);
                    Module(name);
                    Hint(name, "grpc", file, "grpc " + name);
                }
            }
        }

        private void OpenApi(string file, JsonElement obj)
        {
            if (obj.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.Object)
                foreach (var p in paths.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.Object)
                        foreach (var op in p.Value.EnumerateObject())
                            if (VerbOnly.IsMatch(op.Name)) SpecRoute(file, op.Name, p.Name);
            if (obj.TryGetProperty("components", out var components) && components.ValueKind == JsonValueKind.Object) obj = components;
            foreach (var section in obj.EnumerateObject())
                if (section.Name is "definitions" or "schemas" && section.Value.ValueKind == JsonValueKind.Object)
                    foreach (var schema in section.Value.EnumerateObject())
                        if (Valid(schema.Name)) Provides(schema.Name);
        }

        private void OpenApiYaml(string file, string text)
        {
            using var reader = new StringReader(text);
            string? path = null;
            var schemas = -1;
            var indent = -1;
            while (reader.ReadLine() is { } line)
            {
                var key = line.TrimStart();
                if (key.Length == 0 || key.StartsWith('#')) continue;
                var depth = line.Length - key.Length;
                if (depth <= schemas) schemas = indent = -1;
                if (key is "schemas:" or "definitions:") { schemas = depth; continue; }
                if (schemas >= 0)
                {
                    if (indent < 0) indent = depth;
                    var colon = key.IndexOf(':');
                    if (depth == indent && colon > 0 && Valid(key[..colon])) Provides(key[..colon]);
                }
                if (depth == 0) path = null;
                var p = YamlPath.Match(line);
                if (p.Success) path = p.Groups[1].Value;
                else if (path != null && YamlVerb.Match(line) is { Success: true } m) SpecRoute(file, m.Groups[1].Value, path);
            }
        }

        private void SpecRoute(string file, string verb, string path)
        {
            Route(verb, path, file, spec: true);
        }
    }
}
