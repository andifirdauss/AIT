using System.Text.Json.Nodes;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerAgent
{
    // The planner can read a skill's supporting files with its read tools. unitTests: how the project adds new tests,
    // null when it has no unit test catalog. stream: commit_tasks is offered (PlanStream).
    private async Task<JsonObject> SystemMessageAsync(AiNode node, IReadOnlyList<ToolsNodeGroup> groups, bool directRead, bool autoTesting, UnitTestAuthoring? unitTests,
        PlanStream? stream, CancellationToken cancellationToken) =>
        ChatMessages.System(await prompts.BuildAsync(
            AgentPrompts.Planner + AgentPrompts.PlannerRuntime(groups, directRead, autoTesting, unitTests, stream?.ExecutesEarly),
            node, cancellationToken, canReadFiles: true));
}
