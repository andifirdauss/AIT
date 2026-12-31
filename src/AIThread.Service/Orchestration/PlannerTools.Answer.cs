using System.Text.Json.Nodes;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public static partial class PlannerTools
{
    // Keep this allowlist separate from the general catalogue: new actions are not automatically read-only.
    internal static JsonArray ForAnswer(bool canAsk, bool canGit, IReadOnlyList<ToolsNodeGroup> groups, bool directRead)
    {
        var tools = new JsonArray();
        foreach (var name in Delegable)
        {
            if (!CanInspect(name) || !canGit && Git.Contains(name) || !directRead && groups.Any(g => g.Tools.Contains(name))) continue;
            tools.Add(Definition(name));
        }
        foreach (var name in Skeleton) tools.Add(Definition(name));
        if (groups.Count > 0) tools.Add(InvestigateDefinition(groups));
        if (canAsk) tools.Add(AskUserDefinition());
        tools.Add(AnswerDefinition());
        return tools;
    }

    internal static JsonArray ForGit(bool canAsk, bool canGit, bool canCommand)
    {
        var tools = new JsonArray();
        if (canGit) tools.Add(Definition(GitStatus));
        if (canCommand) tools.Add(RunCommandDefinition());
        if (canAsk) tools.Add(AskUserDefinition());
        tools.Add(AnswerDefinition());
        return tools;
    }

    internal static bool CanInspect(string name) => name is ListDirectory or FindFiles or SearchText or FindSymbol or FindReferences
        or ReadFile or SearchMemory or ReadMemory or ReadThread || Git.Contains(name) || Skeleton.Contains(name);

    internal static JsonObject AnswerDefinition() => ChatMessages.Function(SubmitPlan,
        "Give the developer a final answer based on the evidence, without any executor tasks.", Schema("""
        {
          "type": "object",
          "properties": { "answer": { "type": "string", "description": "The complete answer in the developer's language." } },
          "required": ["answer"],
          "additionalProperties": false
        }
        """));
}
