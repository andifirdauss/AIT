using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;

namespace AIThread.Service.Workspace;

// find_references for one C# symbol, bound by its declaration (file + 1-based line/column), through Roslyn Workspaces.
// Only solutions the machine trusts (AIThread:WorkspaceSearch:TrustedReferenceSolutions, exact paths) are opened:
// loading a solution evaluates its MSBuild files. One solution stays loaded, reused across calls; before each call the
// edited source files are re-read into it, and a changed .sln/.csproj or an added/removed .cs file loads it again.
// FindAsync returns null when the target cannot be bound (no trusted solution holds the file, load failed, no symbol
// at the position): the caller falls back to the name search.
internal sealed class SemanticReferences : IDisposable
{
    private const int MaxResults = 120;
    private const int MaxOutputChars = 24_000;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Loaded? _loaded;

    private sealed class Loaded(string solutionPath, MSBuildWorkspace workspace, Solution solution, int failures)
    {
        public string SolutionPath { get; } = solutionPath;
        public MSBuildWorkspace Workspace { get; } = workspace;
        public Solution Solution { get; set; } = solution;
        public int Failures { get; } = failures;
        public Dictionary<string, DateTime> Documents { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, DateTime> BuildFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SourceFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<string?> FindAsync(WorkspaceScope scope, IReadOnlyList<string> trustedSolutions, string declarationPath, int line, int column,
        string? path, CancellationToken cancellationToken)
    {
        if (line < 1 || column < 1 || trustedSolutions.Count == 0) return null;
        if (!scope.TryResolveForRead(declarationPath, out var declaration, out _) || !File.Exists(declaration)) return null;
        if (!string.Equals(Path.GetExtension(declaration), ".cs", StringComparison.OrdinalIgnoreCase)) return null;

        string? filter = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!scope.TryResolveForRead(path, out var resolved, out var error)) return $"Error: {error}";
            if (!Directory.Exists(resolved) && !File.Exists(resolved)) return $"Error: '{path}' does not exist.";
            filter = resolved;
        }

        // The closest trusted solution above the file first.
        var candidates = trustedSolutions
            .Where(s => !string.IsNullOrWhiteSpace(s) && Path.IsPathFullyQualified(s) && File.Exists(s))
            .Select(s => Path.GetFullPath(s))
            .Where(s => Inside(declaration, Path.GetDirectoryName(s)!))
            .OrderByDescending(s => Path.GetDirectoryName(s)!.Length)
            .ToList();

        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (var solutionPath in candidates)
            {
                var loaded = await CurrentAsync(solutionPath, cancellationToken);
                if (loaded is null) continue;
                var document = loaded.Solution.Projects.SelectMany(p => p.Documents)
                    .FirstOrDefault(d => d.FilePath is { } p && string.Equals(Path.GetFullPath(p), declaration, StringComparison.OrdinalIgnoreCase));
                if (document is null) continue;
                return await FindInAsync(scope, loaded, document, line, column, filter, cancellationToken);
            }
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<string?> FindInAsync(WorkspaceScope scope, Loaded loaded, Document document, int line, int column, string? filter,
        CancellationToken cancellationToken)
    {
        var text = await document.GetTextAsync(cancellationToken);
        if (line > text.Lines.Count) return null;
        var textLine = text.Lines[line - 1];
        if (column - 1 > textLine.Span.Length) return null;
        var position = textLine.Start + column - 1;

        var symbol = await SymbolFinder.FindSymbolAtPositionAsync(document, position, cancellationToken);
        if (symbol is null || !symbol.Locations.Any(location => location.IsInSource
            && string.Equals(location.SourceTree?.FilePath, document.FilePath, StringComparison.OrdinalIgnoreCase)
            && location.SourceSpan.Contains(position))) return null;

        var references = await SymbolFinder.FindReferencesAsync(symbol, loaded.Solution, cancellationToken);
        var lines = new SortedSet<(string Path, int Line)>(Comparer<(string Path, int Line)>.Create((a, b) =>
        {
            var byPath = StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
            return byPath != 0 ? byPath : a.Line.CompareTo(b.Line);
        }));
        foreach (var location in references.SelectMany(r => r.Locations))
        {
            if (location.IsCandidateLocation || location.IsImplicit) continue;
            var span = location.Location.GetLineSpan();
            if (span.Path is not { Length: > 0 } file) continue;
            var full = Path.GetFullPath(file);
            if (!Readable(scope, full) || (filter is not null && !Inside(full, filter))) continue;
            lines.Add((full, span.StartLinePosition.Line + 1));
        }

        var display = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var builder = new StringBuilder();
        if (loaded.Failures > 0)
            builder.Append($"Note: {loaded.Failures} MSBuild load problem(s) in {Path.GetFileName(loaded.SolutionPath)}; references in projects that did not load may be missing.\n");
        if (lines.Count == 0)
            return builder.Append($"No references to {display} (semantic, bound to the declaration).").ToString();

        var files = lines.Select(l => l.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        builder.Append($"{Math.Min(lines.Count, MaxResults)} reference(s) to {display} in {files} file(s) (semantic, bound to the declaration; other overloads and same-named members excluded):\n");
        var shown = 0;
        foreach (var (file, number) in lines)
        {
            if (shown++ >= MaxResults)
            {
                builder.Append($"... (stopped at {MaxResults} references; narrow with path)\n");
                break;
            }
            builder.Append(scope.ToDisplay(file)).Append(':').Append(number).Append('\n');
        }
        var output = builder.ToString();
        return output.Length <= MaxOutputChars ? output : output[..MaxOutputChars] + "\n... (output truncated)";
    }

    // The loaded solution, brought up to date with the disk; null when it cannot be loaded.
    private async Task<Loaded?> CurrentAsync(string solutionPath, CancellationToken cancellationToken)
    {
        if (_loaded is { } loaded && string.Equals(loaded.SolutionPath, solutionPath, StringComparison.OrdinalIgnoreCase))
        {
            if (!BuildFilesChanged(loaded) && SourceFiles(loaded.Solution, solutionPath).SetEquals(loaded.SourceFiles))
            {
                Refresh(loaded);
                return loaded;
            }
        }

        _loaded?.Workspace.Dispose();
        _loaded = null;
        var workspace = MSBuildWorkspace.Create();
        try
        {
            var solution = await workspace.OpenSolutionAsync(solutionPath, cancellationToken: cancellationToken);
            var failures = workspace.Diagnostics.Count(d => d.Kind == WorkspaceDiagnosticKind.Failure);
            var fresh = new Loaded(solutionPath, workspace, solution, failures);
            Stamp(fresh.BuildFiles, solutionPath);
            foreach (var project in solution.Projects)
            {
                if (project.FilePath is { } projectFile) Stamp(fresh.BuildFiles, projectFile);
                foreach (var document in project.Documents)
                    if (document.FilePath is { } file) Stamp(fresh.Documents, file);
            }
            fresh.SourceFiles = SourceFiles(solution, solutionPath);
            _loaded = fresh;
            return fresh;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            workspace.Dispose();
            return null;
        }
        catch (OperationCanceledException)
        {
            workspace.Dispose();
            throw;
        }
    }

    // Edited documents get their new text; the solution keeps its compilation caches for the rest.
    private static void Refresh(Loaded loaded)
    {
        var solution = loaded.Solution;
        var changed = new Dictionary<string, (SourceText Text, DateTime Stamp)>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in loaded.Solution.Projects.SelectMany(p => p.Documents))
        {
            if (document.FilePath is not { } file || !loaded.Documents.TryGetValue(file, out var known)) continue;
            var now = WriteTime(file);
            if (now == known) continue;
            if (!changed.TryGetValue(file, out var update))
                changed[file] = update = (SourceText.From(now == DateTime.MinValue ? string.Empty : File.ReadAllText(file), Encoding.UTF8), now);
            solution = solution.WithDocumentText(document.Id, update.Text);
        }
        foreach (var (file, update) in changed) loaded.Documents[file] = update.Stamp;
        loaded.Solution = solution;
    }

    private static bool BuildFilesChanged(Loaded loaded) => loaded.BuildFiles.Any(f => WriteTime(f.Key) != f.Value);

    // Every .cs file under the solution's project folders (build output and VCS folders left out): a file added or
    // removed there changes what an SDK-style project compiles.
    private static HashSet<string> SourceFiles(Solution solution, string solutionPath)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = solution.Projects.Select(p => p.FilePath is { } f ? Path.GetDirectoryName(f) : null)
            .Where(d => d is not null).Select(d => d!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (roots.Count == 0) roots.Add(Path.GetDirectoryName(solutionPath)!);
        foreach (var root in roots)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                try
                {
                    foreach (var file in Directory.EnumerateFiles(directory, "*.cs")) result.Add(file);
                    foreach (var child in Directory.EnumerateDirectories(directory))
                        if (!WorkspaceScope.IsIgnoredDirectoryName(Path.GetFileName(child))
                            && (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    // Unreadable folder: not part of what the projects compile here either.
                }
            }
        }
        return result;
    }

    private static void Stamp(Dictionary<string, DateTime> stamps, string file) => stamps[Path.GetFullPath(file)] = WriteTime(file);

    private static DateTime WriteTime(string file) => File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;

    private static bool Readable(WorkspaceScope scope, string full)
    {
        if (scope.IsProtected(full)) return false;
        return !scope.IsInside(full) || !scope.IsIgnoredPath(scope.ToRelative(full));
    }

    private static bool Inside(string full, string directoryOrFile)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryOrFile));
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
               || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _loaded?.Workspace.Dispose();
        _loaded = null;
        _gate.Dispose();
    }
}
