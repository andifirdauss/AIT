using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIThread.Service.Discovery;

public static partial class IntegrationDetector
{
    private sealed partial class Scan
    {
        private static string? FileType(string file)
        {
            var name = Path.GetFileName(file).ToLowerInvariant();
            var ext = Path.GetExtension(name);
            if (name == ".env" || name.StartsWith(".env.")) return "env";
            if (name == ".gitmodules") return "submodule";
            if (name == "package.json") return "npm";
            if (name.StartsWith("appsettings") && ext == ".json") return "config";
            if (ext is ".csproj" or ".fsproj" or ".vbproj" || name == "directory.packages.props") return "project";
            if (ext is ".yaml" or ".yml" or ".json")
            {
                if (name.Contains("swagger") || name.Contains("openapi")) return "openapi";
                if (name.StartsWith("docker-compose") || name.StartsWith("compose.")) return "compose";
                if (file.StartsWith(".github/workflows/") || name.StartsWith(".gitlab-ci") || name.StartsWith("azure-pipelines")) return "ci";
            }
            if (name == "jenkinsfile") return "ci";
            if (ext == ".proto") return "grpc";
            if (name.Contains(".min.") || name.Contains(".bundle.") || name.Contains(".test.") || name.Contains(".spec.")) return null;
            return ext is ".cs" or ".js" or ".ts" or ".jsx" or ".tsx" or ".mjs" or ".vue" or ".java" or ".py" or ".go" or ".php" ? "code" : null;
        }

        private static readonly HashSet<string> Sections = new(IgnoreCase) { "services", "apis", "endpoints", "clients" };
        private static readonly Regex EnvKey = Pattern(@"^[ \t]*(?:export[ \t]+)?([a-z][a-z0-9_.]{1,100})[ \t]*=");
        private static readonly Regex UrlKey = Pattern(@"(?:[-_.:]*(?:base[-_]?url|baseaddress|url|uri|endpoint|host|address))$");
        private static readonly Regex Prefix = Pattern(@"^(?:(?:vite|react_app|next_public|vue_app|public|services|apis|endpoints|clients)[_:.-]+)+");
        private static readonly Regex Assembly = Pattern(@"<(?:AssemblyName|RootNamespace|PackageId)>\s*([\w.-]+)\s*<");
        private static readonly Regex Reference = Pattern("""<(Project|Package)Reference\s+[^>]*?\bInclude\s*=\s*["']([^"'<>]{1,300})["']""");
        private static readonly Regex Library = Pattern(@"(?:[._-](?:api|client|contracts?|sdk|services?|shared|internal|models|events|messages|common))$|^(?:internal|company|corp)[._-]");
        private static readonly Regex PublicPackage = Pattern(@"^(?:microsoft|system|google|amazon|azure|grpc|aws|newtonsoft|swashbuckle|rabbitmq|docker|angular|types|babel|eslint|vue|nestjs|mui|vitejs|testing-library|opentelemetry)[./-]");
        private static readonly Regex RemoteLine = Pattern("""^\s*url\s*=\s*["']?([^\s"']+)""");
        private static readonly Regex Pipeline = Pattern("""(?:^\s*(?:-\s*)?(?:repository|project|uses|deployment|checkout|name)\s*:\s*|\bgit\s+clone\s+|\bgit\s+url:\s*)["']?([^\s"']{2,250})""");
        private static readonly Regex ServiceLine = Pattern(@"^( +)([a-z][\w.-]*):\s*");
        private static readonly Regex Depends = Pattern(@"^\s*depends_on:\s*\[([^\]]+)\]");
        private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

        private void Inspect(string type, string file, string text)
        {
            if (type is "env" or "project" or "ci" or "submodule" or "code" or "grpc")
            {
                lineStarts.Clear();
                lineStarts.Add(0);
                for (var i = 0; i < text.Length; i++)
                    if (text[i] == '\n' || text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')) lineStarts.Add(i + 1);
            }
            switch (type)
            {
                case "env":
                    foreach (Match m in EnvKey.Matches(text))
                    {
                        var key = m.Groups[1].Value;
                        var start = m.Index + m.Length;
                        var line = text.AsSpan(start, Math.Min(512, text.Length - start));
                        var end = line.IndexOfAny('\r', '\n');
                        Config(file, Line(m.Index), key, "", (end < 0 ? line : line[..end]).Trim().ToString().Trim('"', '\''));
                    }
                    break;
                case "config": case "npm": case "openapi" when file.EndsWith(".json", StringComparison.OrdinalIgnoreCase):
                    JsonSignals(type, file, text);
                    break;
                case "project":
                    if (file.EndsWith("proj", StringComparison.OrdinalIgnoreCase)) Identity(Path.GetFileNameWithoutExtension(file));
                    foreach (Match m in Assembly.Matches(text)) Identity(m.Groups[1].Value);
                    foreach (Match m in Reference.Matches(text))
                    {
                        var path = m.Groups[2].Value.Replace('\\', '/');
                        if (m.Groups[1].Value.Equals("Package", StringComparison.OrdinalIgnoreCase))
                        {
                            if (Library.IsMatch(path) && !PublicPackage.IsMatch(path)) Hint(path, "nuget", file, Line(m.Index));
                        }
                        else if (Outside(file, path)) Hint(Path.GetFileNameWithoutExtension(path), type, file, Line(m.Index));
                    }
                    break;
                case "compose": Compose(file, text); break;
                case "ci": case "submodule":
                    foreach (Match m in (type == "ci" ? Pipeline : RemoteLine).Matches(text))
                    {
                        var value = m.Groups[1].Value;
                        if (value.StartsWith("actions/", StringComparison.OrdinalIgnoreCase)) continue;
                        var remote = RepositoryRemote.Normalize(value);
                        if (remote == null && (value.Contains(':') || value.Contains('?') || value.Contains('#'))) continue;
                        var repo = remote ?? value.Split('@')[0];
                        if (remote == null && !repo.Contains('/') && !m.Value.Contains("deployment", StringComparison.OrdinalIgnoreCase)) continue;
                        var name = repo.Split('/')[^1];
                        Hint(name.EndsWith(".git") ? name[..^4] : name, type, file, Line(m.Groups[1].Index), remote: remote);
                    }
                    break;
                case "openapi": OpenApiYaml(file, text); break;
                case "grpc": Proto(file, text); break;
                case "code": Source(file, text); break;
            }
        }

        // Compare path depth lexically, never stat or open a referenced project.
        private static bool Outside(string file, string path)
        {
            if (Path.IsPathRooted(path)) return true;
            var depth = file.Count(c => c == '/');
            foreach (var part in path.Split('/'))
            {
                if (part is "" or ".") continue;
                depth += part == ".." ? -1 : 1;
                if (depth < 0) return true;
            }
            return false;
        }

        private void Config(string file, int line, string key, string prefix, string value)
        {
            if (Sensitive.IsMatch(key)) return;
            var stem = Prefix.Replace(key, "");
            if (UrlKey.IsMatch(stem))
            {
                stem = UrlKey.Replace(stem, "");
                if (stem.Length == 0) stem = prefix;
            }
            else if (!Sections.Contains(prefix) && !stem.EndsWith("_API", StringComparison.OrdinalIgnoreCase)) return;
            string? host = null, location = null;
            if (value.Length < 512)
                Url(value, out host, out _, out location, redirect: IgnoreCase.Equals(stem, "Redirect") ||
                    IgnoreCase.Equals(stem, "Callback") || IgnoreCase.Equals(stem, "Return"));
            if (stem.Length == 0 || Generic.IsMatch(stem))
            {
                if (host == null) return;
                stem = host;
            }
            Hint(stem.Replace(':', '.').Replace("__", "."), "config", file, line, location: location);
        }

        // Token offsets refer to UTF-8 bytes, not characters. Count newlines once in token order.
        private void JsonSignals(string type, string file, string text)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            string? ownScope = null;
            if (type == "npm")
            {
                using var doc = JsonDocument.Parse(bytes, JsonOptions);
                var obj = doc.RootElement;
                if (obj.ValueKind != JsonValueKind.Object) return;
                if (obj.TryGetProperty("name", out var project) && project.ValueKind == JsonValueKind.String)
                {
                    var package = project.GetString()!;
                    var slash = package.LastIndexOf('/');
                    Identity(package[(slash + 1)..]);
                    if (slash > 1 && package[0] == '@') ownScope = package[..(slash + 1)];
                }
            }
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return;
            var parents = new string[65];
            var offset = 0;
            var line = 1;
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName) continue;
                var depth = reader.CurrentDepth;
                var key = reader.GetString()!;
                while (offset < reader.TokenStartIndex)
                {
                    if (bytes[offset] == '\n' || bytes[offset] == '\r' && bytes[offset + 1] != '\n') line++;
                    offset++;
                }
                reader.Read();
                if (reader.TokenType == JsonTokenType.StartArray || type == "config" && (key.Length > 100 || Sensitive.IsMatch(key)))
                {
                    reader.Skip();
                    continue;
                }
                parents[depth] = key;
                var parent = parents[depth - 1] ?? "";
                if (type == "openapi")
                {
                    if (depth == 3 && parents[1] == "paths" && VerbOnly.IsMatch(key) && reader.TokenType == JsonTokenType.StartObject)
                        SpecRoute(file, line, key, parent);
                    if ((depth == 2 || depth == 3 && parents[1] == "components") && parent is "definitions" or "schemas" && Valid(key))
                        Provides(key, file, line, "spec");
                }
                else if (reader.TokenType == JsonTokenType.String)
                {
                    if (type == "config") Config(file, line, key, parent, reader.GetString()!);
                    else if (depth == 2 && parent is "dependencies" or "peerDependencies" or "optionalDependencies")
                    {
                        var name = key[(key.LastIndexOf('/') + 1)..];
                        var spec = reader.GetString()!;
                        if (spec.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                            ? Outside(file, spec[5..].Replace('\\', '/'))
                            : !PublicPackage.IsMatch(key.TrimStart('@')) && (Library.IsMatch(name) || ownScope != null && key.StartsWith(ownScope, StringComparison.OrdinalIgnoreCase)))
                            Hint(name, "npm", file, line);
                    }
                }
            }
        }

        private void Compose(string file, string text)
        {
            var services = false;
            var indent = 0;
            var dependencies = -1;
            var number = 0;
            using var reader = new StringReader(text);
            while (reader.ReadLine() is { } line)
            {
                number++;
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
                if (!char.IsWhiteSpace(line[0])) services = line.StartsWith("services:");
                if (!services) continue;
                var key = line.TrimStart();
                var depth = line.Length - key.Length;
                if (depth <= dependencies) dependencies = -1;
                if (key.StartsWith("depends_on:")) dependencies = depth;
                else if (dependencies >= 0 && key.StartsWith("- ")) Hint(key[2..].Trim(' ', '\'', '"'), "compose", file, number);
                var m = ServiceLine.Match(line);
                if (m.Success)
                {
                    if (indent == 0) indent = m.Groups[1].Length;
                    if (m.Groups[1].Length == indent) Hint(m.Groups[2].Value, "compose", file, number);
                }
                var links = Depends.Match(line);
                if (links.Success)
                    foreach (var dep in links.Groups[1].Value.Split(',')) Hint(dep.Trim(' ', '\'', '"'), "compose", file, number);
            }
        }
    }
}
