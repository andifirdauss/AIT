using System.Text.Json.Nodes;
using AIThread.Service.Databases;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    private async Task<PlannerToolOutcome> AnalyzeDatabaseAsync(string tool, PlannerInput input, JsonObject args, CancellationToken cancellationToken)
    {
        var database = FindDatabase(input, args, out var error);
        if (database is null) return new PlannerToolOutcome(error!, null, true);
        try
        {
            var output = await DatabaseAnalysis.RunAsync(tool, database, args, databases, cancellationToken);
            return new PlannerToolOutcome(output, null, output.StartsWith("Error:", StringComparison.Ordinal));
        }
        catch (DatabaseToolException ex)
        {
            return new PlannerToolOutcome($"Error: {ex.ForModel}", null, true);
        }
    }
}
