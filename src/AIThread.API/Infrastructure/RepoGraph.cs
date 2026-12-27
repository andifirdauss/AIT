using System.Text.RegularExpressions;
using AIThread.Service.Testing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AIThread.API.Infrastructure;

public static class RepoGraph
{
    public sealed record Coverage(Guid ProjectId, int Files, bool Partial);
    public sealed record Site(Guid ProjectId, string File, int Line, string Layer, string Symbol);
    public sealed record Edge(int From, int To, int Line);
    public sealed record Report(List<Coverage> Coverage, List<Site> Sites, List<Edge> Edges, List<int[]> Flows,
        List<int> Candidates, bool Limited);

    private static Regex Pattern(string expression) => new(expression, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Client = Pattern("""\b(?:(?:api|axios|http)\.(get|post|put|patch|delete)|fetch)\s*\(\s*[`"'](/[^`"'\s?#]{1,180})[?#`"']""");
    private static readonly Regex Verb = Pattern("""\bmethod\s*:\s*['"](GET|POST|PUT|PATCH|DELETE)['"]""");
    private static readonly Regex FetchOptions = Pattern("""\G(?:[?#][^`"'\r\n]*[`"'])?\s*,\s*\{([^{}]{0,1024})""");
    private static readonly Regex Parameter = Pattern(@"\$\{[^}]+\}");
    private static readonly Regex Table = Pattern(@"\b(create\s+table|from|join|update|insert\s+into)\s+(?:\[?\w+\]?\.)?\[?([a-z_]\w{0,63})\b");
    private static readonly Regex Sensitive = Pattern(@"password|secret|credential|token|api[_-]?key|ghp_|sk-|AKIA[0-9A-Z]{16}|[a-z0-9_\-]{48}");
    private static readonly Regex Template = Pattern(@"^/[a-z0-9_./{}:*?\-]{1,180}$");
    private static int Line(SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    public static Report Analyze(IReadOnlyDictionary<Guid, string> registered, Guid[] ids, CancellationToken ct = default)
    {
        var boundaries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in registered.Values.Where(Path.IsPathFullyQualified))
        {
            try { boundaries.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { /* Invalid registration; Scan reports partial coverage. */ }
        }
        var graph = new Index();
        var coverage = new List<Coverage>();
        foreach (var id in ids.Distinct())
            coverage.Add(graph.Limited ? new(id, 0, true) : RepoSources.Scan(id, registered[id], boundaries, (file, text) =>
            {
                graph.Read(id, file, text, ct);
                return !graph.Limited;
            }, ct));
        return graph.Resolve(coverage, ct);
    }

    private sealed class Index
    {
        private readonly List<Site> sites = [];
        private readonly List<(CodeRoute Route, int Node)> routes = [];
        private readonly List<(int Node, int Line, string Verb, string Path)> clients = [];
        private readonly Dictionary<int, List<int>> aliases = [];
        private readonly Dictionary<(Guid Project, string Owner, string Receiver), string> receivers = [];
        private readonly Dictionary<int, string> owners = [];
        private readonly List<(int From, int Line, string Key)> calls = [];
        private readonly List<(string Key, int Node)> declarations = [];
        private readonly HashSet<Edge> links = [];
        private bool limited;
        public bool Limited => limited;

        private int Add(Site site)
        {
            if (sites.Count >= 12000) { limited = true; return -1; }
            sites.Add(site);
            return sites.Count - 1;
        }

        public void Read(Guid project, string file, string source, CancellationToken ct)
        {
            if (limited) return;
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension == ".cs")
            {
                ReadMethods(project, file, source, ct);
                return;
            }
            int line = 0, offset = 0;
            using var reader = new StringReader(source);
            while (reader.ReadLine() is { } text && !limited)
            {
                ct.ThrowIfCancellationRequested();
                line++;
                var start = offset;
                offset += text.Length;
                if (offset < source.Length && source[offset] == '\r') offset++;
                if (offset < source.Length && source[offset] == '\n') offset++;
                var trimmed = text.TrimStart();
                if (trimmed.StartsWith("//") || trimmed.StartsWith("--") || trimmed.StartsWith("/*") || trimmed.StartsWith("*") || trimmed.StartsWith("<!--")) continue;
                if (extension == ".sql")
                {
                    foreach (Match table in Table.Matches(text))
                    {
                        if (!table.Groups[1].Value.StartsWith("create", StringComparison.OrdinalIgnoreCase)) continue;
                        var name = table.Groups[2].Value;
                        if (!Sensitive.IsMatch(name)) declarations.Add(("db:" + name, Add(new(project, file, line, "DB", name))));
                    }
                    continue;
                }
                foreach (Match match in Client.Matches(text))
                {
                    var verb = match.Groups[1].Value;
                    if (verb.Length == 0)
                    {
                        var end = start + match.Index + match.Length;
                        if (source[end - 1] is '?' or '#') end--;
                        var options = FetchOptions.Match(source, end);
                        if (options.Success) verb = Verb.Match(options.Groups[1].Value).Groups[1].Value;
                    }
                    if (verb.Length == 0) verb = "GET";
                    // Use the client literal for matching only. Never return a request URL, query, or payload.
                    var path = Parameter.Replace(match.Groups[2].Value, "{value}");
                    if (Template.IsMatch(path)) clients.Add((Add(new(project, file, line, "UI", verb.ToUpperInvariant())), line, verb, path));
                }
            }
        }

        private void ReadMethods(Guid project, string file, string source, CancellationToken ct)
        {
            var endpoints = source.Contains("Controller", StringComparison.Ordinal) ? AspNetRoutes.Parse(source, file).ToLookup(r => r.Line) : null;
            var root = CSharpSyntaxTree.ParseText(source, cancellationToken: ct).GetRoot(ct);
            foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                var owner = type.Identifier.ValueText;
                if (Sensitive.IsMatch(owner)) continue;
                // Resolve constructor-injected interfaces and fields even when declared in another partial file.
                void Remember(string name, TypeSyntax? syntax)
                {
                    var typeName = syntax switch
                    {
                        IdentifierNameSyntax simple => simple.Identifier.ValueText,
                        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                        _ => null
                    };
                    if (typeName == null) return;
                    if (typeName.Length > 1 && typeName[0] == 'I' && char.IsUpper(typeName[1])) typeName = typeName[1..];
                    receivers[(project, owner, name)] = typeName;
                }
                if (type.ParameterList != null)
                    foreach (var parameter in type.ParameterList.Parameters) Remember(parameter.Identifier.ValueText, parameter.Type);
                foreach (var field in type.Members.OfType<FieldDeclarationSyntax>())
                    foreach (var variable in field.Declaration.Variables) Remember(variable.Identifier.ValueText, field.Declaration.Type);
                foreach (var property in type.Members.OfType<PropertyDeclarationSyntax>())
                {
                    var name = property.Identifier.ValueText;
                    if (property.Type.ToString().Contains("DbSet<", StringComparison.Ordinal) && !Sensitive.IsMatch(name))
                        declarations.Add(("set:" + name, Add(new(project, file, Line(property.Identifier), "DB", name))));
                    else Remember(name, property.Type);
                }
                foreach (var method in type.Members.OfType<MethodDeclarationSyntax>())
                {
                    ct.ThrowIfCancellationRequested();
                    if (limited) return;
                    var name = method.Identifier.ValueText;
                    if (Sensitive.IsMatch(name) || (method.Body == null && method.ExpressionBody == null)) continue;
                    var line = Line(method.Identifier);
                    var action = method.AttributeLists.SelectMany(list => list.Attributes)
                        .FirstOrDefault(a => a.Name.ToString().EndsWith("ActionName", StringComparison.Ordinal))
                        ?.ArgumentList?.Arguments.FirstOrDefault()?.Expression as LiteralExpressionSyntax;
                    var handler = owner + "." + (action?.Token.ValueText ?? (name.Length > 5 && name.EndsWith("Async", StringComparison.Ordinal) ? name[..^5] : name));
                    var api = endpoints?[line].Where(r => r.Handler == handler
                        && !r.Conventional && Template.IsMatch(r.Path) && !Sensitive.IsMatch(r.Path)).ToArray() ?? [];
                    if (api.Length == 0 && !owner.EndsWith("Service") && !owner.EndsWith("Repository") && !owner.EndsWith("Store") && !owner.EndsWith("Handler")) continue;
                    var symbol = owner + "." + name;
                    var node = Add(new(project, file, line, api.Length > 0 ? "API" : "Service", symbol));
                    if (node < 0) return;
                    owners[node] = owner;
                    if (api.Length == 0) declarations.Add((symbol, node));
                    foreach (var endpoint in api)
                    {
                        var target = endpoint == api[0] ? node : Add(sites[node]);
                        if (target < 0) return;
                        if (target != node)
                        {
                            if (!aliases.TryGetValue(node, out var list)) aliases[node] = list = [];
                            list.Add(target);
                        }
                        sites[target] = sites[target] with { Symbol = $"{endpoint.Method} {endpoint.Path} · {symbol}" };
                        routes.Add((endpoint, target));
                    }
                    foreach (var syntax in method.DescendantNodes())
                    {
                        if (calls.Count + clients.Count >= 80000) { limited = true; return; }
                        if (syntax is MemberAccessExpressionSyntax member)
                        {
                            var variable = member.Expression switch
                            {
                                IdentifierNameSyntax receiver => receiver.Identifier.ValueText,
                                MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } self => self.Name.Identifier.ValueText,
                                ThisExpressionSyntax => owner,
                                _ => null
                            };
                            if (variable == null) continue;
                            var field = member.Name.Identifier.ValueText;
                            var at = Line(member.Name.Identifier);
                            if (member.Parent is InvocationExpressionSyntax invocation)
                            {
                                if (field is "GetAsync" or "PostAsync" or "PutAsync" or "PatchAsync" or "DeleteAsync" or "GetFromJsonAsync" or "PostAsJsonAsync" or "PutAsJsonAsync"
                                    && invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax literalPath
                                    && Template.IsMatch(literalPath.Token.ValueText))
                                {
                                    var verb = field[..field.IndexOfAny(['A', 'F'])];
                                    clients.Add((node, at, verb, literalPath.Token.ValueText));
                                }
                                else calls.Add((node, at, variable + "." + field));
                            }
                            else calls.Add((node, at, "set:" + variable + "." + field));
                        }
                        else if (syntax is InvocationExpressionSyntax { Expression: IdentifierNameSyntax local })
                            calls.Add((node, Line(local.Identifier), owner + "." + local.Identifier.ValueText));
                        else if (syntax is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression))
                        {
                            var at = Line(literal.Token);
                            var offset = 0;
                            foreach (Match match in Table.Matches(literal.Token.Text))
                            {
                                if (calls.Count >= 80000) { limited = true; return; }
                                at += literal.Token.Text.AsSpan(offset, match.Index - offset).Count('\n');
                                offset = match.Index;
                                calls.Add((node, at, "db:" + match.Groups[2].Value));
                            }
                        }
                    }
                }
            }
        }

        public Report Resolve(List<Coverage> coverage, CancellationToken ct)
        {
            var targets = declarations.Where(d => d.Node >= 0).ToLookup(d => d.Key, d => d.Node, StringComparer.OrdinalIgnoreCase);
            var uncertain = new HashSet<int>();
            void Connect(int from, int to, int line)
            {
                if (from == to) return;
                if (links.Count >= 80000) { limited = true; return; }
                links.Add(new(from, to, line));
                if (!aliases.TryGetValue(from, out var alternatives)) return;
                foreach (var alias in alternatives)
                {
                    if (links.Count >= 80000) { limited = true; break; }
                    links.Add(new(alias, to, line));
                }
            }
            foreach (var call in calls.Distinct())
            {
                ct.ThrowIfCancellationRequested();
                var key = call.Key;
                var project = sites[call.From].ProjectId;
                var dot = key.IndexOf('.');
                if (dot >= 0)
                {
                    bool set = key.StartsWith("set:", StringComparison.Ordinal);
                    var receiver = key[(set ? 4 : 0)..dot];
                    var type = receivers.GetValueOrDefault((project, owners[call.From], receiver), receiver.TrimStart('_'));
                    if (set)
                    {
                        if (!type.EndsWith("db", StringComparison.OrdinalIgnoreCase) && !type.EndsWith("context", StringComparison.OrdinalIgnoreCase)) continue;
                        key = "set:" + key[(dot + 1)..];
                    }
                    else key = type + key[dot..];
                }
                var matches = targets[key];
                if (!matches.Any() && key.StartsWith("set:", StringComparison.Ordinal)) matches = targets["db:" + key[4..]];
                if (!matches.Any()) continue;
                var local = matches.Where(n => sites[n].ProjectId == project);
                var choices = local.Any() ? local : matches;
                if (choices.Skip(1).Any()) { uncertain.UnionWith(choices); continue; }
                Connect(call.From, choices.First(), call.Line);
            }
            var byPrefix = routes.ToLookup(r => Prefix(r.Route.Path), StringComparer.OrdinalIgnoreCase);
            var checks = 0;
            foreach (var clientsByPath in clients.Where(c => c.Node >= 0).GroupBy(c => (c.Path, c.Verb)))
            {
                ct.ThrowIfCancellationRequested();
                var (path, verb) = clientsByPath.Key;
                var group = byPrefix[Prefix(path)];
                if ((checks += group.Count()) > 1000000) { limited = true; break; }
                var matches = AspNetRoutes.Matching(verb, path, group.Select(g => g.Route).ToArray());
                if (matches.Count == 1)
                {
                    var target = group.First(g => g.Route == matches[0]).Node;
                    foreach (var client in clientsByPath) Connect(client.Node, target, client.Line);
                }
                else if (matches.Count > 1)
                {
                    var ambiguous = matches.ToHashSet();
                    uncertain.UnionWith(group.Where(g => ambiguous.Contains(g.Route)).Select(g => g.Node));
                }
            }
            var inbound = links.Select(e => e.To).ToHashSet();
            var candidates = Enumerable.Range(0, sites.Count).Where(n => !inbound.Contains(n) && !uncertain.Contains(n)
                && (sites[n].Layer == "API" || sites[n].Layer == "Service" && sites[n].Symbol.Contains("Service."))).ToList();
            var next = links.Select(e => (e.From, e.To)).Distinct().ToLookup(e => e.From, e => e.To);
            var flows = new List<int[]>();
            foreach (var start in links.Where(e => sites[e.From].Layer == "UI").Select(e => e.From)
                .Concat(routes.Select(r => r.Node).Where(n => !inbound.Contains(n))))
            {
                ct.ThrowIfCancellationRequested();
                var queue = new Queue<int[]>();
                var queued = 1;
                queue.Enqueue([start]);
                while (queue.TryDequeue(out var path))
                {
                    if (flows.Count >= 500) { limited = true; break; }
                    var children = next[path[^1]];
                    var terminal = true;
                    foreach (var child in children)
                    {
                        if (path.Contains(child)) continue;
                        if (path.Length >= 10 || queued >= 150) { limited = true; break; }
                        terminal = false;
                        queue.Enqueue([.. path, child]);
                        queued++;
                    }
                    if (terminal && path.Length > 1) flows.Add(path);
                }
                if (flows.Count >= 500) { limited = true; break; }
            }
            return new(coverage, sites, links.ToList(), flows, candidates, limited);
        }

        private static string Prefix(string path) => path.Trim('/').Split('/')[0];
    }
}
