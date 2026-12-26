using System.Text.Json;

namespace AIThread.UI.Hosting.Desktop;

internal static class DesktopTools
{
    internal static readonly JsonElement Empty = JsonSerializer.SerializeToElement(new { });
    private static readonly object Search = new
    {
        type = "object",
        properties = new { query = new { type = "string", description = "Short topic, module or file name. Never send a prompt, transcript, credential or secret." } },
        additionalProperties = false
    };
    private static readonly object NoArguments = new { type = "object", properties = Empty, additionalProperties = false };
    private static readonly object Report = new
    {
        type = "object",
        properties = new
        {
            module = new { type = "string", description = "Affected project module.", minLength = 1 },
            summary = new { type = "string", description = "Concise factual change and rationale. No secrets, raw prompts or transcripts.", minLength = 1 },
            files = new { type = "array", items = new { type = "string" }, description = "Changed project-relative paths." },
            keywords = new { type = "array", items = new { type = "string" } },
            tests = new { type = "string", description = "Actual results or comma-separated UT-0001 IDs for catalog verification. Never invent test results." },
            business = new { type = "boolean", description = "Propose a business wiki page instead of a project memory." },
            commit = new { type = "string", description = "Actual Git commit hash, if known." },
            changeId = new { type = "string", format = "uuid", description = "Matching ID from ait_pending_changes, if known." }
        },
        required = new[] { "module", "summary" },
        additionalProperties = false
    };

    private sealed record Tool(string Name, string Description, object InputSchema);
    private static readonly Tool[] Tools =
    [
        new("ait_get_context", "Get the project's context before starting work.", Search),
        new("ait_search_memory", "Find relevant project memory by topic or module.", Search),
        new("ait_get_business_rules", "Read documented business rules for this project.", Search),
        new("ait_get_code_map", "Find project files and modules related to a topic.", Search),
        new("ait_get_change_history", "Read the history of changes in this project.", Search),
        new("ait_get_tests", "Find existing project tests. Does not execute tests.", Search),
        new("ait_pending_changes", "List observed changes awaiting a report in this project.", NoArguments),
        new("ait_save_memory", "Propose a project memory for human review. Does not approve or publish it.", Report),
        new("ait_report_change", "Propose a report after changing code, including affected files and test evidence, for human review.", Report),
        new("ait_propose_business_update", "Propose a documented business rule change for human review.", Report)
    ];

    internal static object List(string project) => Tools.Select(t => new
    {
        name = t.Name,
        description = $"[{project}] {t.Description}",
        inputSchema = t.InputSchema,
        annotations = new { readOnlyHint = t.InputSchema != Report, destructiveHint = false, openWorldHint = false }
    });

    internal static bool Accepts(string name, JsonElement args)
    {
        var tool = Array.Find(Tools, t => t.Name == name);
        if (tool is null || args.ValueKind != JsonValueKind.Object) return false;
        if (tool.InputSchema == NoArguments) return args.GetPropertyCount() == 0;
        if (tool.InputSchema == Search)
            return args.GetPropertyCount() == 0 || (args.GetPropertyCount() == 1 && args.TryGetProperty("query", out var query)
                && query.ValueKind == JsonValueKind.String);
        if (!args.TryGetProperty("module", out _) || !args.TryGetProperty("summary", out _)) return false;
        foreach (var field in args.EnumerateObject())
        {
            var value = field.Value;
            var valid = field.Name switch
            {
                "module" or "summary" => value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()),
                "files" or "keywords" => value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String),
                "tests" or "commit" => value.ValueKind == JsonValueKind.String,
                "business" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "changeId" => value.ValueKind == JsonValueKind.String && value.TryGetGuid(out _),
                _ => false
            };
            if (!valid) return false;
        }
        return true;
    }
}
