using System.Diagnostics;
using System.Text.Json.Nodes;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    private async Task<string> FindCallsAsync(WorkspaceScope scope, JsonObject args, CodeLookupTiming timing, CancellationToken cancellationToken)
    {
        var name = Str(args, "name")?.Trim() ?? string.Empty;
        name = name[(name.LastIndexOf('.') + 1)..];
        if (name.Length == 0 || name.Length > 200)
            return "Error: provide a callee name of 1–200 characters.";

        var requestedPath = Str(args, "path") ?? ".";
        if (!scope.TryResolve(requestedPath, out var path, out var error)) return $"Error: {error}";
        if (!CallSiteSearch.IsReadable(scope, path)) return "Error: search path is missing or is not a readable project file or folder.";

        var requestedDeclaration = Str(args, "declarationPath");
        var line = Int(args, "line");
        var column = Int(args, "column");
        var fallbackNote = string.Empty;
        if (requestedDeclaration is not null || line is not null || column is not null)
        {
            if (string.IsNullOrWhiteSpace(requestedDeclaration) || line is not > 0 || column is not > 0)
                return "Error: pass declarationPath, line and column together (1-based C# method identifier position).";
            if (!scope.TryResolve(requestedDeclaration, out var declaration, out error)) return $"Error: {error}";
            if (!File.Exists(declaration) || !CallSiteSearch.IsReadable(scope, declaration)
                || !string.Equals(Path.GetExtension(declaration), ".cs", StringComparison.OrdinalIgnoreCase))
                return "Error: declarationPath must be a readable C# file within the project.";

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                var result = await _references.FindAsync(scope, options.Value.WorkspaceSearch.TrustedReferenceSolutions,
                    declaration, line.Value, column.Value, path, timing, deadline.Token, callsOnly: true);
                if (result is not null) return result;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                timing.SemanticTimedOut = true;
            }
            fallbackNote = "C# semantic binding unavailable at that declaration (untrusted/unloaded solution, invalid method position, or timeout).\n";
        }

        var started = Stopwatch.GetTimestamp();
        try
        {
            return fallbackNote + await CallSiteSearch.CandidatesAsync(scope, path, name, cancellationToken);
        }
        finally
        {
            CodeLookupTiming.Add(ref timing.Fallback, started);
        }
    }
}
