using System.Diagnostics;
using System.Text.Json.Nodes;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    private async Task<string> FindReferencesAsync(WorkspaceScope scope, JsonObject args, CodeLookupTiming timing, CancellationToken cancellationToken)
    {
        var name = Str(args, "name") ?? string.Empty;
        var path = Str(args, "path");
        if (Str(args, "declarationPath") is { } declaration && Int(args, "line") is { } line && Int(args, "column") is { } column)
        {
            var result = await _references.FindAsync(scope, options.Value.WorkspaceSearch.TrustedReferenceSolutions,
                declaration, line, column, path, timing, cancellationToken);
            if (result is not null) return result;
        }
        var started = Stopwatch.GetTimestamp();
        try
        {
            return "Name matches only (may include other overloads and same-named symbols).\n"
                + new SymbolSearch(scope).FindReferences(name, path);
        }
        finally
        {
            CodeLookupTiming.Add(ref timing.Fallback, started);
        }
    }
}
