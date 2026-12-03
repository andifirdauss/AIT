using System.Diagnostics;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AIThread.Service.Workspace;

internal static class CallSiteSearch
{
    private const int MaxFiles = 20_000;
    private const int MaxFileBytes = 1_000_000;
    private const int MaxResults = 120;
    private const int MaxOutputChars = 24_000;
    private static readonly TimeSpan ScanBudget = TimeSpan.FromSeconds(10);

    public static async Task<string> CandidatesAsync(WorkspaceScope scope, string searchPath, string name, CancellationToken cancellationToken)
    {
        var results = new StringBuilder();
        var count = 0;
        var visited = 0;
        var incomplete = false;
        var clock = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ScanBudget);
        var files = File.Exists(searchPath) ? [searchPath] : scope.EnumerateFiles(searchPath, MaxFiles, skipLinks: true);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (clock.Elapsed >= ScanBudget)
            {
                incomplete = true;
                break;
            }

            visited++;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is not (".cs" or ".js" or ".mjs" or ".cjs" or ".jsx" or ".ts" or ".tsx")
                || scope.IsProtected(file) || scope.IsIgnoredPath(scope.ToRelative(file))) continue;

            IReadOnlyList<int>? lines;
            try
            {
                // The starting directory is checked by the caller; the walk skips linked directories.
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (info.Length > MaxFileBytes)
                {
                    incomplete = true;
                    continue;
                }
                var content = await File.ReadAllTextAsync(file, deadline.Token);
                if (content.Contains('\0')) continue;
                lines = ext == ".cs" ? CSharpLines(content, name, deadline.Token) :
                    !content.Contains(name, StringComparison.Ordinal) && !content.Contains('\\') ? [] :
                    TreeSitterSymbols.FindCallLines(ext, content, name, deadline.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                incomplete = true;
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                incomplete = true;
                continue;
            }

            if (lines is null)
            {
                incomplete = true;
                continue;
            }
            if (lines.Count == 0) continue;
            var relative = scope.ToRelative(file);
            foreach (var line in lines)
            {
                if (count == MaxResults || results.Length + relative.Length + 16 > MaxOutputChars)
                    return Format(results, count, name, incomplete: true);
                results.Append("  ").Append(relative).Append(':').Append(line).Append('\n');
                count++;
            }
        }
        return Format(results, count, name, incomplete || visited == MaxFiles);
    }

    public static bool IsReadable(WorkspaceScope scope, string path)
    {
        if (!scope.IsInside(path) || scope.IsProtected(path) || scope.IsIgnoredPath(scope.ToRelative(path))
            || Directory.Exists(path) && scope.IsIgnoredDirectoryPath(path)) return false;
        try
        {
            // The configured root itself is trusted; linked descendants can escape it or cycle.
            for (var current = path; !string.Equals(current, scope.Root, StringComparison.OrdinalIgnoreCase); current = Path.GetDirectoryName(current)!)
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static IReadOnlyList<int> CSharpLines(string content, string name, CancellationToken cancellationToken)
    {
        // Escaped C# identifiers can bind to the same name even when the literal spelling is not in the file.
        if (!content.Contains(name, StringComparison.Ordinal) && !content.Contains('\\')) return [];
        var tree = CSharpSyntaxTree.ParseText(content, cancellationToken: cancellationToken);
        var lines = new SortedSet<int>();
        foreach (var invocation in tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var callee = invocation.Expression switch
            {
                SimpleNameSyntax simple => simple,
                MemberAccessExpressionSyntax access => access.Name,
                MemberBindingExpressionSyntax binding => binding.Name,
                _ => null
            };
            if (callee?.Identifier.ValueText == name && !callee.Identifier.IsMissing)
                lines.Add(tree.GetLineSpan(callee.Identifier.Span, cancellationToken).StartLinePosition.Line + 1);
        }
        return [.. lines];
    }

    private static string Format(StringBuilder results, int count, string name, bool incomplete) =>
        $"Syntax candidates for '{name}' ({count} line(s); unbound callee names, not verified targets; C#/JS/TS only):\n"
        + (count == 0 ? "  (none found in the files searched)\n" : results.ToString())
        + (incomplete ? "Search incomplete (scan/output limit or unreadable/unparseable source); narrow with path.\n" : string.Empty);
}
