using System.Text.Json;
using System.Text.RegularExpressions;
using AIThread.Common.DTOs;
using AIThread.Service.Security;
using AIThread.Service.Workspace;

namespace AIThread.Service.Discovery;

// No process, network, or resolution of referenced files. All inferred edges are suggestions.
public static partial class IntegrationDetector
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Skip = new(IgnoreCase)
    {
        "bin", "obj", "node_modules", "vendor", "packages", "dist", "build", "target", "coverage", "artifacts",
        "TestResults", "tests", "test", "__tests__", "__pycache__", "migrations", "Pods"
    };
    private const int MaxFile = 512 * 1024;

    public static IntegrationProfile Read(string root, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(root) || root.StartsWith(@"\\") || root.StartsWith("//"))
            return new([], [], [], [], true, UnresolvedHttp: []);
        var folder = new DirectoryInfo(root);
        if (IsTestProject(folder.Name)) return new([], [], [], [], UnresolvedHttp: []);
        var scan = new Scan(folder.FullName, ct);
        try
        {
            if (folder.Parent == null || !folder.Exists || SecretPaths.IsProtected(folder.FullName, null, null))
                return new([], [], [], [], true, UnresolvedHttp: []);
            for (var dir = folder; dir != null; dir = dir.Parent)
                if (Linked(dir)) return new([], [], [], [], true, UnresolvedHttp: []);
            var settings = new FileInfo(Path.Combine(folder.FullName, ProjectKeyResolver.OverrideFile));
            if (settings.Directory is { Exists: true } parent && (Linked(parent) || Nested(parent)
                || settings.Exists && (Linked(settings) || settings.Length > MaxFile))) return new([], [], [], [], true, UnresolvedHttp: []);
            scan.Walk(folder, SecretPolicy.Load(folder.FullName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { scan.Partial = true; }
        return scan.Result();
    }

    private static bool IsTestProject(string name) => name.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase);
    private static bool Linked(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0;
    private static bool Nested(DirectoryInfo dir) => Path.Exists(Path.Combine(dir.FullName, ".git"));
    private static Regex Pattern(string pattern, bool sensitive = false) => new(pattern,
        RegexOptions.CultureInvariant | RegexOptions.Multiline | (sensitive ? RegexOptions.None : RegexOptions.IgnoreCase),
        TimeSpan.FromMilliseconds(100));

    private sealed partial class Scan(string root, CancellationToken ct)
    {
        private readonly HashSet<string> names = new(IgnoreCase);
        private readonly HashSet<string> modules = new(IgnoreCase);
        private readonly HashSet<string> contracts = new(IgnoreCase);
        private readonly HashSet<IntegrationSite> providers = [];
        private readonly List<int> lineStarts = [];

        private int Line(int index)
        {
            var position = lineStarts.BinarySearch(index);
            return position < 0 ? ~position : position + 1;
        }
        private readonly Dictionary<string, Signal> hints = new(IgnoreCase);
        public bool Partial;

        private sealed class Signal(string name, string kind, string file)
        {
            public string Name = name;
            public string Kind = kind;
            public string File = file;
            public string? Remote;
            public readonly HashSet<string> Contracts = new(IgnoreCase);
            public readonly HashSet<IntegrationSite> Sites = [];
        }

        public void Walk(DirectoryInfo folder, SecretPolicy policy)
        {
            Identity(folder.Name);
            var queue = new Queue<(DirectoryInfo Folder, int Depth)>();
            queue.Enqueue((folder, 0));
            var entries = 24000;
            var files = 4000;
            long bytes = 32 * 1024 * 1024;
            while (queue.TryDequeue(out var item))
            {
                try
                {
                    foreach (var entry in item.Folder.EnumerateFileSystemInfos())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (--entries < 0) { Partial = true; return; }
                        if (Linked(entry) || entry.Name.Any(char.IsControl)) continue;
                        if (entry is DirectoryInfo dir)
                        {
                            if (Skip.Contains(dir.Name) || dir.Name.StartsWith('.') && dir.Name != ".github"
                                || IsTestProject(dir.Name) || dir.Name.EndsWith(".Migrations", StringComparison.OrdinalIgnoreCase)
                                || IsBundledWebAssetDirectory(item.Folder.Name, dir.Name)
                                || SecretPaths.IsProtected(dir.FullName, root, policy) || Nested(dir)) continue;
                            if (item.Depth >= 16) { Partial = true; continue; }
                            queue.Enqueue((dir, item.Depth + 1));
                            continue;
                        }
                        var file = (FileInfo)entry;
                        var relative = Path.GetRelativePath(root, file.FullName).Replace('\\', '/');
                        if (relative.Length > 300 || relative.Contains(':') || entry.Name.Contains('\\')) { Partial = true; continue; }
                        var type = FileType(relative);
                        if (type == null || SecretPaths.IsProtected(file.FullName, root, policy)) continue;
                        try
                        {
                            var length = file.Length;
                            if (length > MaxFile) { Partial = true; continue; }
                            if (--files < 0 || (bytes -= length) < 0) { Partial = true; return; }
                            var text = File.ReadAllText(file.FullName);
                            if (!text.Contains('\0')) Inspect(type, relative, text);
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or RegexMatchTimeoutException or JsonException)
                        { Partial = true; }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Partial = true; }
            }
        }

        // Skip packaged themes before walking them: their build manifests and demo calls are not app evidence.
        private static bool IsBundledWebAssetDirectory(string parent, string name) =>
            IgnoreCase.Equals(parent, "wwwroot") &&
            (IgnoreCase.Equals(name, "lib") || IgnoreCase.Equals(name, "theme") || IgnoreCase.Equals(name, "themes"));

        private static readonly Regex Identifier = Pattern(@"\A[a-z][a-z0-9_.-]{1,89}\z");
        private static readonly Regex Sensitive = Pattern(@"password|passwd|secret|token|credential|api[-_.]?key|connectionstring|privatekey|gh[pousr]_|github_pat_|[a-z0-9]{36}");
        private static readonly Regex Generic = Pattern(@"^(?:api|client|service[s]?|server|web|app|http[s]?|localhost|base|url|endpoint|host|db|database|redis|postgres(?:ql)?|mysql|mongo(?:db)?|rabbitmq|kafka|nginx|sqlserver|mssql|auth|health|swagger|openapi|default|common|shared|internal|public|v\d+)$");
        private static readonly Regex Suffix = Pattern(@"(?:[-_.]*(?:api|service|client|grpc|contracts|sdk))+$");
        private static bool Valid(string name) => Identifier.IsMatch(name) && !Sensitive.IsMatch(name);
        private static string Key(string name) => Suffix.Replace(name, "").Replace("-", "").Replace("_", "").Replace(".", "");

        private void Identity(string name)
        {
            if (Valid(name) && names.Count < 256) names.Add(name);
        }

        private void Module(string name)
        {
            if (Valid(name) && !Generic.IsMatch(name) && modules.Count < 256) modules.Add(name);
        }

        private static void Site(HashSet<IntegrationSite> sites, int limit, string file, int line, string kind, string? contract)
        {
            if (sites.Count < limit && !Sensitive.IsMatch(file)) sites.Add(new(file, line, kind, contract));
        }

        private void Provides(string contract, string file, int line, string kind)
        {
            if (contracts.Count >= 2000 && !contracts.Contains(contract)) { Partial = true; return; }
            contracts.Add(contract);
            Site(providers, 4000, file, line, kind, contract);
        }

        private void Hint(string name, string kind, string file, int line, string? contract = null, string? remote = null,
            string? evidence = null, string? location = null)
        {
            if (!Valid(name) || Generic.IsMatch(name)) return;
            var key = Key(name);
            if (key.Length < 2 || Generic.IsMatch(key)) return;
            if (!hints.TryGetValue(key, out var signal))
            {
                if (hints.Count >= 256) { Partial = true; return; }
                hints[key] = signal = new(name, kind, file);
            }
            if (remote != null || signal.Kind == "http" && kind != "http")
            {
                signal.Name = name;
                signal.Kind = kind;
                signal.File = file;
                signal.Remote = remote;
            }
            if (contract != null && !signal.Contracts.Contains(contract))
            {
                if (signal.Contracts.Count >= 100) return;
                signal.Contracts.Add(contract);
            }
            Site(signal.Sites, 64, file, line, evidence ?? kind, contract);
            if (location != null) Site(signal.Sites, 64, file, line, location, contract);
        }

        public IntegrationProfile Result()
        {
            ct.ThrowIfCancellationRequested();
            if (httpSources.Count != 0)
            {
                ScanCSharpHttp(httpSources.Where(s => s.File.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToArray());
                foreach (var (file, text) in httpSources)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) ScanWebHttp(file, text);
                }
            }
            var self = names.Select(Key).ToHashSet(IgnoreCase);
            var links = new List<IntegrationHint>();
            foreach (var (key, signal) in hints.OrderBy(p => p.Key, IgnoreCase))
            {
                if (self.Contains(key) && !signal.Sites.Any(s => s.Kind == "external")) continue;
                links.Add(new(signal.Name, signal.Kind, Sensitive.IsMatch(signal.File) ? signal.Kind : signal.File,
                    signal.Contracts.Order(IgnoreCase).ToArray(), signal.Remote, signal.Sites.ToArray()));
            }
            return new(names.Order(IgnoreCase).ToArray(), contracts.Order(IgnoreCase).ToArray(),
                modules.Order(IgnoreCase).ToArray(), links.ToArray(), Partial, providers.ToArray(),
                unresolvedHttp.OrderBy(s => s.Path, IgnoreCase).ThenBy(s => s.Line).ThenBy(s => s.Contract, IgnoreCase).ToArray());
        }
    }
}
