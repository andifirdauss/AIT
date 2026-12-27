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
            switch (type)
            {
                case "env":
                    foreach (Match m in EnvKey.Matches(text))
                    {
                        var key = m.Groups[1].Value;
                        if (Config(file, key)) continue;
                        var start = m.Index + m.Length;
                        var line = text.AsSpan(start, Math.Min(512, text.Length - start));
                        var end = line.IndexOfAny('\r', '\n');
                        Host(file, (end < 0 ? line : line[..end]).Trim().ToString().Trim('"', '\''));
                    }
                    break;
                case "config": case "npm": case "openapi" when file.EndsWith(".json", StringComparison.OrdinalIgnoreCase):
                    using (var doc = JsonDocument.Parse(text, JsonOptions))
                    {
                        var obj = doc.RootElement;
                        if (obj.ValueKind != JsonValueKind.Object) return;
                        if (type == "config") Settings(file, obj, "");
                        else if (type == "npm") Packages(file, obj);
                        else OpenApi(file, obj);
                    }
                    break;
                case "project":
                    if (file.EndsWith("proj", StringComparison.OrdinalIgnoreCase)) Identity(Path.GetFileNameWithoutExtension(file));
                    foreach (Match m in Assembly.Matches(text)) Identity(m.Groups[1].Value);
                    foreach (Match m in Reference.Matches(text))
                    {
                        var path = m.Groups[2].Value.Replace('\\', '/');
                        if (m.Groups[1].Value.Equals("Package", StringComparison.OrdinalIgnoreCase))
                        {
                            if (Library.IsMatch(path) && !PublicPackage.IsMatch(path)) Hint(path, "nuget", file);
                        }
                        else if (Outside(file, path)) Hint(Path.GetFileNameWithoutExtension(path), type, file);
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
                        Hint(name.EndsWith(".git") ? name[..^4] : name, type, file, remote: remote);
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

        private void Settings(string file, JsonElement obj, string prefix)
        {
            foreach (var p in obj.EnumerateObject())
            {
                var key = p.Name;
                if (key.Length > 100 || Sensitive.IsMatch(key)) continue;
                if (p.Value.ValueKind == JsonValueKind.Object) Settings(file, p.Value, key);
                else if (p.Value.ValueKind == JsonValueKind.String && !Config(file, key, prefix))
                    Host(file, p.Value.GetString()!);
            }
        }

        private void Host(string file, string value)
        {
            if (value.Length < 512 && Url(value, out var host, out _) && host != null) Hint(host, "config", file);
        }

        // Only unnamed URL settings need the local service host. Never inspect other values.
        private bool Config(string file, string key, string prefix = "")
        {
            if (Sensitive.IsMatch(key)) return true;
            var stem = Prefix.Replace(key, "");
            if (UrlKey.IsMatch(stem))
            {
                stem = UrlKey.Replace(stem, "");
                if (stem.Length == 0) stem = prefix;
            }
            else if (!Sections.Contains(prefix) && !stem.EndsWith("_API", StringComparison.OrdinalIgnoreCase)) return true;
            if (stem.Length == 0 || Generic.IsMatch(stem)) return false;
            Hint(stem.Replace(':', '.').Replace("__", "."), "config", file);
            return true;
        }

        private void Packages(string file, JsonElement obj)
        {
            string? ownScope = null;
            if (obj.TryGetProperty("name", out var project) && project.ValueKind == JsonValueKind.String)
            {
                var package = project.GetString()!;
                var slash = package.LastIndexOf('/');
                Identity(package[(slash + 1)..]);
                if (slash > 1 && package[0] == '@') ownScope = package[..(slash + 1)];
            }
            foreach (var section in obj.EnumerateObject())
            {
                if (section.Name is not ("dependencies" or "peerDependencies" or "optionalDependencies") || section.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var dep in section.Value.EnumerateObject())
                {
                    if (dep.Value.ValueKind != JsonValueKind.String) continue;
                    var name = dep.Name[(dep.Name.LastIndexOf('/') + 1)..];
                    var spec = dep.Value.GetString()!;
                    if (spec.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Outside(file, spec[5..].Replace('\\', '/'))) Hint(name, "npm", file);
                        continue;
                    }
                    // A registry scope alone does not imply a service or repository relationship.
                    if (!PublicPackage.IsMatch(dep.Name.TrimStart('@')) &&
                        (Library.IsMatch(name) || ownScope != null && dep.Name.StartsWith(ownScope, StringComparison.OrdinalIgnoreCase)))
                        Hint(name, "npm", file);
                }
            }
        }

        private void Compose(string file, string text)
        {
            var services = false;
            var indent = 0;
            var dependencies = -1;
            using var reader = new StringReader(text);
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
                if (!char.IsWhiteSpace(line[0])) services = line.StartsWith("services:");
                if (!services) continue;
                var key = line.TrimStart();
                var depth = line.Length - key.Length;
                if (depth <= dependencies) dependencies = -1;
                if (key.StartsWith("depends_on:")) dependencies = depth;
                else if (dependencies >= 0 && key.StartsWith("- ")) Hint(key[2..].Trim(' ', '\'', '"'), "compose", file);
                var m = ServiceLine.Match(line);
                if (m.Success)
                {
                    if (indent == 0) indent = m.Groups[1].Length;
                    if (m.Groups[1].Length == indent) Hint(m.Groups[2].Value, "compose", file);
                }
                var links = Depends.Match(line);
                if (links.Success)
                    foreach (var dep in links.Groups[1].Value.Split(',')) Hint(dep.Trim(' ', '\'', '"'), "compose", file);
            }
        }
    }
}
