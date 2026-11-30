using System.Text.Json.Nodes;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    private async Task<string> FindReferencesAsync(WorkspaceScope scope, JsonObject args, CancellationToken cancellationToken)
    {
        var name = Str(args, "name") ?? string.Empty;
        var path = Str(args, "path");
        if (Str(args, "declarationPath") is { } declaration && Int(args, "line") is { } line && Int(args, "column") is { } column)
        {
            var result = await _references.FindAsync(scope, options.Value.WorkspaceSearch.TrustedReferenceSolutions,
                declaration, line, column, path, cancellationToken);
            if (result is not null) return result;
        }
        return "Name matches only (may include other overloads and same-named symbols).\n"
            + new SymbolSearch(scope).FindReferences(name, path);
    }
}
